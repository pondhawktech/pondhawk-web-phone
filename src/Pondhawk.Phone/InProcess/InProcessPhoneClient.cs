// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.InProcess;

/// <summary>
/// The phone, running inside the app that shows it.
/// </summary>
/// <remarks>
/// <para>
/// Behaves as the phone-backed client does, so one user interface works with either. There is no
/// connection to lose here: the client goes from disconnected to connected once, and back once.
/// </para>
/// <para>
/// Owns the provider it is given, and disposes it. Like the provider, it cannot be started again
/// after it has stopped.
/// </para>
/// </remarks>
internal sealed class InProcessPhoneClient : IPhoneClient, IPhoneEventSource
{
    private readonly ILogger _logger;
    private readonly PhoneCoordinator _coordinator;
    private readonly IAudioLevelProvider? _levels;
    private readonly InProcessPhoneClientOptions _options;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _gate = new();
    private readonly List<EventReader> _readers = [];

    private Task? _start;
    private PhoneConnectionState _connectionState = PhoneConnectionState.Disconnected;
    private PhoneSnapshot? _snapshot;
    private bool _disposed;

    /// <summary>Creates a phone. Nothing starts until <see cref="ConnectAsync"/>.</summary>
    /// <param name="provider">The telephony stack. This client disposes it.</param>
    /// <param name="options">How the phone behaves.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">Where the phone's diagnostics go.</param>
    public InProcessPhoneClient(
        IPhoneProvider provider,
        InProcessPhoneClientOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<PhoneCoordinator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        _options = options ?? new InProcessPhoneClientOptions();
        _logger = (ILogger?)logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _levels = provider.Capabilities.Supports(PhoneFeatures.AudioLevels) ? provider as IAudioLevelProvider : null;
        _coordinator = new PhoneCoordinator(
            provider,
            HostInstanceId.New(),
            _options.Coordinator,
            timeProvider,
            logger: logger);

        _coordinator.EventEmitted += OnEvent;
    }

    /// <inheritdoc />
    public event EventHandler<PhoneSnapshot>? SnapshotChanged;

    /// <inheritdoc />
    public event EventHandler<PhoneConnectionState>? ConnectionStateChanged;

    /// <inheritdoc />
    public PhoneConnectionState ConnectionState
    {
        get
        {
            lock (_gate)
            {
                return _connectionState;
            }
        }
    }

    /// <inheritdoc />
    public PhoneSnapshot? CurrentSnapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    /// <inheritdoc />
    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            _start ??= StartAsync();
            return _start.WaitAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _coordinator.StopAsync(cancellationToken).ConfigureAwait(false);
        SetConnectionState(PhoneConnectionState.Disconnected);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        await DisconnectAsync().ConfigureAwait(false);
        await _coordinator.DisposeAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }

    /// <inheritdoc />
    public Task<CommandResult> RegisterAsync(RegistrationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SubmitAsync(new RegisterCommand(request) { Id = CommandId.New() }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<CommandResult> UnregisterAsync(AccountId accountId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new UnregisterCommand(accountId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult<CallId>> MakeCallAsync(DialRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SubmitAsync<CallId>(new MakeCallCommand(request) { Id = CommandId.New() }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<CommandResult> AnswerAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new AnswerCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> RejectAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new RejectCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> HangUpAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new HangUpCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> HoldAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new HoldCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> ResumeAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new ResumeCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SwitchToAsync(CallId callId, CancellationToken cancellationToken = default) =>
        SubmitAsync(new SwitchToCallCommand(callId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SetMutedAsync(bool muted, CancellationToken cancellationToken = default) =>
        SubmitAsync(new SetMuteCommand(muted) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SetRecordingAsync(CallId callId, bool enabled, CancellationToken cancellationToken = default) =>
        SubmitAsync(new SetRecordingCommand(callId, enabled) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SetDoNotDisturbAsync(bool enabled, CancellationToken cancellationToken = default) =>
        SubmitAsync(new SetDoNotDisturbCommand(enabled) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> EndWrapUpAsync(CancellationToken cancellationToken = default) =>
        SubmitAsync(new EndWrapUpCommand { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> ExtendWrapUpAsync(CancellationToken cancellationToken = default) =>
        SubmitAsync(new ExtendWrapUpCommand { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SendDtmfAsync(
        CallId callId,
        DtmfDigit digit,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(new SendDtmfCommand(callId, digit) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> SendDtmfAsync(
        CallId callId,
        DtmfDigit digit,
        TimeSpan duration,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(new SendDtmfCommand(callId, digit, duration) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> BlindTransferAsync(
        CallId callId,
        string destination,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(new BlindTransferCommand(callId, destination) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult<TransferId>> BeginAttendedTransferAsync(
        CallId callId,
        string destination,
        CancellationToken cancellationToken = default) =>
        SubmitAsync<TransferId>(
            new BeginAttendedTransferCommand(callId, destination) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> CompleteAttendedTransferAsync(
        TransferId transferId,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> CancelAttendedTransferAsync(
        TransferId transferId,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() }, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<AudioDevice>> GetAudioDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (ConnectionState != PhoneConnectionState.Connected)
        {
            throw new InvalidOperationException("The phone is not running.");
        }

        await _coordinator.RefreshAudioDevicesAsync(cancellationToken).ConfigureAwait(false);
        return _coordinator.AvailableDevices;
    }

    /// <inheritdoc />
    public Task<CommandResult> SelectAudioDevicesAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return SubmitAsync(new SelectAudioDevicesCommand(selection) { Id = CommandId.New() }, cancellationToken);
    }

    IAsyncEnumerable<PhoneEvent> IPhoneEventSource.ReadEventsAsync(CancellationToken cancellationToken) =>
        ReadEventsAsync(cancellationToken);

    /// <summary>
    /// Reads the event stream. Each reader has its own buffer. One that falls behind it, or reads across a
    /// reconnection, is given a <see cref="PhoneResynchronizedEvent"/> with the whole state, never a gap.
    /// </summary>
    internal async IAsyncEnumerable<PhoneEvent> ReadEventsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var reader = new EventReader(_options.EventReaderQueueCapacity);

        lock (_gate)
        {
            _readers.Add(reader);

            // A new reader starts from a known point rather than mid-stream, so a projection built
            // from it is complete from its first event.
            if (_snapshot is { } snapshot)
            {
                reader.Offer(Resynchronization(snapshot, ResynchronizationReason.InitialConnection), snapshot);
            }
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);

            await foreach (var phoneEvent in reader.Events.ReadAllAsync(linked.Token).ConfigureAwait(false))
            {
                // This event left room, so a reader that fell behind is caught up now. Waiting for
                // the next event would leave it out of date for as long as the phone is quiet.
                lock (_gate)
                {
                    if (_snapshot is { } latest)
                    {
                        reader.CatchUp(latest);
                    }
                }

                yield return phoneEvent;
            }
        }
        finally
        {
            lock (_gate)
            {
                _readers.Remove(reader);
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AudioLevels> ReadAudioLevelsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_levels is null)
        {
            yield break;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);

        await foreach (var levels in _levels.ReadAudioLevelsAsync(linked.Token).ConfigureAwait(false))
        {
            yield return levels;
        }
    }

    private async Task StartAsync()
    {
        SetConnectionState(PhoneConnectionState.Connecting);

        try
        {
            await _coordinator.StartAsync(_options.Provider, _shutdown.Token).ConfigureAwait(false);
        }
        catch
        {
            SetConnectionState(PhoneConnectionState.Disconnected);
            throw;
        }

        PhoneSnapshot snapshot;

        lock (_gate)
        {
            // Taken under the gate: an event raised while this runs waits for it, and is then
            // recognized by its sequence as already included.
            snapshot = _coordinator.CurrentSnapshot;
            _snapshot = snapshot;

            foreach (var reader in _readers)
            {
                reader.Offer(Resynchronization(snapshot, ResynchronizationReason.InitialConnection), snapshot);
            }
        }

        SetConnectionState(PhoneConnectionState.Connected);
        Notify(snapshot);
    }

    private void OnEvent(object? sender, PhoneEvent phoneEvent)
    {
        // Raised on the coordinator's loop, so the current snapshot is the one this event produced.
        var snapshot = _coordinator.CurrentSnapshot;

        lock (_gate)
        {
            if (_snapshot is not { } previous || phoneEvent.Sequence.Value <= previous.Sequence.Value)
            {
                return;
            }

            _snapshot = snapshot;

            foreach (var reader in _readers)
            {
                reader.Offer(phoneEvent, snapshot);
            }
        }

        Notify(snapshot);
    }

    private async Task<CommandResult> SubmitAsync(PhoneCommand command, CancellationToken cancellationToken)
    {
        if (_disposed || ConnectionState != PhoneConnectionState.Connected)
        {
            return NotRunning(command);
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            return await _coordinator.SubmitAsync(command, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NotRunning(command);
        }
        catch (ObjectDisposedException)
        {
            return NotRunning(command);
        }
    }

    private async Task<CommandResult<T>> SubmitAsync<T>(PhoneCommand command, CancellationToken cancellationToken)
    {
        var result = await SubmitAsync(command, cancellationToken).ConfigureAwait(false);

        return result as CommandResult<T>
            ?? new CommandResult<T>(result.Outcome, result.CommandId, result.Failure, default);
    }

    private static CommandResult NotRunning(PhoneCommand command) => CommandResult.Rejected(
        command.Id,
        PhoneFailure.Create(PhoneFailureReason.NetworkUnavailable, "The phone is not running."));

    private void SetConnectionState(PhoneConnectionState state)
    {
        lock (_gate)
        {
            if (_connectionState == state)
            {
                return;
            }

            _connectionState = state;
        }

        Post(() => ConnectionStateChanged?.Invoke(this, state));
    }

    private void Notify(PhoneSnapshot snapshot) => Post(() => SnapshotChanged?.Invoke(this, snapshot));

    private void Post(Action action)
    {
        if (_options.NotificationContext is { } context)
        {
            context.Post(_ => Guarded(action), null);
            return;
        }

        Guarded(action);
    }

    // The app's handlers run here. One that throws is logged, and the phone goes on.
    private void Guarded(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            CoreLog.HandlerFailed(_logger, exception);
        }
    }

    private static PhoneResynchronizedEvent Resynchronization(
        PhoneSnapshot snapshot,
        ResynchronizationReason reason) =>
        new(snapshot, reason)
        {
            HostInstanceId = snapshot.HostInstanceId,
            Sequence = snapshot.Sequence,
            Timestamp = snapshot.Timestamp,
        };

    /// <summary>One reader's queue. A reader that falls behind is resynchronized, never waited for.</summary>
    private sealed class EventReader(int capacity)
    {
        private readonly Channel<PhoneEvent> _channel = Channel.CreateBounded<PhoneEvent>(
            new BoundedChannelOptions(capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

        private bool _behind;

        public ChannelReader<PhoneEvent> Events => _channel.Reader;

        public void Offer(PhoneEvent phoneEvent, PhoneSnapshot current)
        {
            // With FullMode.Wait, TryWrite reports a full queue instead of silently dropping.
            var next = _behind
                ? Resynchronization(current, ResynchronizationReason.ReaderFellBehind)
                : phoneEvent;

            _behind = !_channel.Writer.TryWrite(next);
        }

        public void CatchUp(PhoneSnapshot current)
        {
            if (_behind)
            {
                _behind = !_channel.Writer.TryWrite(
                    Resynchronization(current, ResynchronizationReason.ReaderFellBehind));
            }
        }
    }
}
