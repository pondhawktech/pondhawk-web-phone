// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Pondhawk.Phone;

/// <summary>The phone's events, as an internal stream: what a feed reads.</summary>
internal interface IPhoneEventSource
{
    IAsyncEnumerable<PhoneEvent> ReadEventsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Hands what happens on the phone to its listeners: the <see cref="IPhoneListener"/> services from the start, and
/// any that subscribe later, such as the phone's user interface.
/// </summary>
/// <remarks>
/// Each listener has its own reader, translator and queue, and one task that hands it its events in order. The
/// reader never waits for the listener, so the phone does not either; a slow listener delays only itself.
/// </remarks>
public sealed partial class PhoneActivityFeed : IAsyncDisposable
{
    /// <summary>How many events a listener may fall behind before the oldest are dropped.</summary>
    public const int Capacity = 10_000;

    private readonly IPhoneEventSource _source;
    private readonly IPhoneListener[] _listeners;
    private readonly ILogger _logger;
    private readonly int _capacity;
    private readonly ConcurrentDictionary<Subscription, bool> _subscriptions = new();
    private bool _started;
    private bool _disposed;

    /// <summary>Creates the feed. It hands out nothing until <see cref="Start"/>.</summary>
    /// <param name="phone">The phone. Its events are read once for each listener.</param>
    /// <param name="listeners">The listeners from the start.</param>
    /// <param name="logger">Where a listener's exceptions are logged.</param>
    public PhoneActivityFeed(IPhoneClient phone, IEnumerable<IPhoneListener> listeners, ILogger<PhoneActivityFeed>? logger = null)
        : this(phone, listeners, logger, Capacity)
    {
    }

    internal PhoneActivityFeed(IPhoneClient phone, IEnumerable<IPhoneListener> listeners, ILogger? logger, int capacity)
    {
        ArgumentNullException.ThrowIfNull(phone);
        ArgumentNullException.ThrowIfNull(listeners);

        _source = phone as IPhoneEventSource
            ?? throw new ArgumentException("This phone does not report its events.", nameof(phone));
        _listeners = [.. listeners];
        _logger = logger ?? NullLogger.Instance;
        _capacity = capacity;
    }

    /// <summary>Starts handing events to the listeners from the start. Calling it again does nothing.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        _started = true;
        foreach (var listener in _listeners)
        {
            Subscribe(listener);
        }
    }

    /// <summary>
    /// Hands events to one more listener until the result is disposed. It first learns the phone as it is: its
    /// registration, and each call in progress as started.
    /// </summary>
    public IDisposable Subscribe(IPhoneListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var subscription = new Subscription(this, listener);
        _subscriptions[subscription] = true;
        subscription.Start();
        return subscription;
    }

    /// <summary>Hands out what is queued, for at most two seconds, then stops.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var stopping = _subscriptions.Keys.ToList();
        _subscriptions.Clear();
        await Task.WhenAll(stopping.Select(subscription => subscription.StopAsync(TimeSpan.FromSeconds(2)))).ConfigureAwait(false);
    }

    private sealed class Subscription(PhoneActivityFeed feed, IPhoneListener listener) : IDisposable
    {
        private readonly CancellationTokenSource _reading = new();
        private readonly CancellationTokenSource _handing = new();
        private Channel<PhoneActivity> _queue = null!;
        private int _dropped;
        private Task _reader = Task.CompletedTask;
        private Task _dispatcher = Task.CompletedTask;

        public void Start()
        {
            _queue = Channel.CreateBounded<PhoneActivity>(
                new BoundedChannelOptions(feed._capacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = true,
                },
                _ => Interlocked.Increment(ref _dropped));

            // Off the caller's stack, so neither runs a listener inside Subscribe. In the browser both still run on
            // its one thread, taking turns at each await.
            _reader = Task.Run(ReadAsync);
            _dispatcher = Task.Run(HandOutAsync);
        }

        public void Dispose()
        {
            feed._subscriptions.TryRemove(this, out _);
            _reading.Cancel();
            _handing.Cancel();
        }

        public async Task StopAsync(TimeSpan patience)
        {
            await _reading.CancelAsync().ConfigureAwait(false);
            await Task.WhenAny(_dispatcher, Task.Delay(patience)).ConfigureAwait(false);
            await _handing.CancelAsync().ConfigureAwait(false);
            await _dispatcher.ConfigureAwait(false);
        }

        private async Task ReadAsync()
        {
            var translator = new PhoneActivityTranslator();
            try
            {
                await foreach (var phoneEvent in feed._source.ReadEventsAsync(_reading.Token).ConfigureAwait(false))
                {
                    foreach (var activity in translator.Translate(phoneEvent))
                    {
                        _queue.Writer.TryWrite(activity);
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                // Stopped, or the phone was switched off.
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                FeedLog.ReaderFailed(feed._logger, exception);
            }
            finally
            {
                _queue.Writer.TryComplete();
            }
        }

        private async Task HandOutAsync()
        {
            var token = _handing.Token;
            try
            {
                while (await _queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_queue.Reader.TryRead(out var activity))
                    {
                        if (Interlocked.Exchange(ref _dropped, 0) is var dropped and > 0)
                        {
                            await HandAsync(new ListenerFellBehind(dropped) { At = activity.At }, token).ConfigureAwait(false);
                        }

                        await HandAsync(activity, token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Stopped.
            }
        }

        private async Task HandAsync(PhoneActivity activity, CancellationToken token)
        {
            try
            {
                await listener.OnEventAsync(activity, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                FeedLog.ListenerFailed(feed._logger, listener.GetType().Name, activity.GetType().Name, exception);
            }
        }
    }

    private static partial class FeedLog
    {
        [LoggerMessage(EventId = 2020, Level = LogLevel.Error,
            Message = "Listener {Listener} failed on {Activity}. It is given the next event.")]
        public static partial void ListenerFailed(ILogger logger, string listener, string activity, Exception exception);

        [LoggerMessage(EventId = 2021, Level = LogLevel.Error,
            Message = "The phone's events could not be read for a listener. It is given no more.")]
        public static partial void ReaderFailed(ILogger logger, Exception exception);
    }
}
