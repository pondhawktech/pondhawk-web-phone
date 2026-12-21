// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Threading.Channels;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.ProviderContractTests;

/// <summary>
/// A provider under test, with the far end driveable and its events collected.
/// </summary>
/// <remarks>
/// Every provider supplies one of these. The awkward part is that the contract tests must be able
/// to make the far end do something — answer, hang up — without knowing how. Each provider
/// implements that its own way: the simulation provider has a controller, and a real one needs a
/// PBX or a loopback peer.
/// </remarks>
public abstract class ProviderHarness : IAsyncDisposable
{
    private readonly Channel<ProviderEvent> _events =
        Channel.CreateUnbounded<ProviderEvent>(new UnboundedChannelOptions { SingleReader = true });

    private Task? _pump;
    private CancellationTokenSource? _reading;

    /// <summary>The provider being tested.</summary>
    internal abstract IPhoneProvider Provider { get; }

    /// <summary>Everything the provider has reported so far, in order.</summary>
    internal List<ProviderEvent> Observed { get; } = [];

    /// <summary>Delivers an inbound call, and returns the provider's identifier for it.</summary>
    internal abstract Task<ProviderCallId> DeliverInboundCallAsync(string from);

    /// <summary>Makes the far end answer an outbound call.</summary>
    internal abstract Task AnswerRemotelyAsync(ProviderCallId callId);

    /// <summary>Makes the far end hang up.</summary>
    internal abstract Task HangUpRemotelyAsync(ProviderCallId callId);

    /// <summary>Starts the provider and begins collecting its events.</summary>
    public async Task StartAsync()
    {
        _reading = new CancellationTokenSource();

        await Provider.StartAsync(new ProviderStartOptions(), CancellationToken.None);

        _pump = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var providerEvent in Provider.ReadEventsAsync(_reading.Token))
                    {
                        await _events.Writer.WriteAsync(providerEvent, CancellationToken.None);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected on teardown.
                }
                finally
                {
                    _events.Writer.TryComplete();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Waits for an event the provider reports, collecting everything seen on the way.</summary>
    /// <typeparam name="TEvent">The event to wait for.</typeparam>
    /// <param name="predicate">Which one, when several are possible.</param>
    /// <returns>The matching event.</returns>
    internal async Task<TEvent> WaitForAsync<TEvent>(Func<TEvent, bool>? predicate = null)
        where TEvent : ProviderEvent
    {
        predicate ??= _ => true;

        var match = Observed.OfType<TEvent>().FirstOrDefault(predicate);
        if (match is not null)
        {
            return match;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            await foreach (var providerEvent in _events.Reader.ReadAllAsync(timeout.Token))
            {
                Observed.Add(providerEvent);

                if (providerEvent is TEvent typed && predicate(typed))
                {
                    return typed;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Falls through to the report below.
        }

        throw new TimeoutException(
            $"The provider never reported a {typeof(TEvent).Name}. It reported: " +
            string.Join(", ", Observed.Select(e => e.GetType().Name)));
    }

    /// <summary>Drains whatever the provider has reported without waiting for anything in particular.</summary>
    public async Task DrainAsync()
    {
        while (_events.Reader.TryRead(out var providerEvent))
        {
            Observed.Add(providerEvent);
        }

        await Task.Yield();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_reading is not null)
        {
            await _reading.CancelAsync();
        }

        await Provider.DisposeAsync();

        if (_pump is not null)
        {
            await Task.WhenAny(_pump, Task.Delay(TimeSpan.FromSeconds(2)));
        }

        _reading?.Dispose();
        GC.SuppressFinalize(this);
    }
}
