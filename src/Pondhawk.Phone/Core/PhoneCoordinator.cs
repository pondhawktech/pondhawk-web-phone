// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// The two-line coordinator. Owns authoritative call state and every product decision the phone
/// makes.
/// </summary>
/// <remarks>
/// <para>
/// <b>One loop, no locks.</b> Commands, provider events, elapsed deadlines and the results of
/// provider calls all enter a single mailbox and are processed one at a time by one loop. Nothing
/// in this class is contended, so nothing in it is locked.
/// </para>
/// <para>
/// <b>The loop never awaits a provider call.</b> A provider call is dispatched to a separate task
/// and its result re-enters the mailbox. This is not an optimization: if the loop parked inside
/// <c>MakeCallAsync</c>, a caller hanging up during a dial could not be observed until the dial
/// returned, and the race conditions this runtime exists to survive would be untestable.
/// </para>
/// <para>
/// <b>Deadlines are messages.</b> Every timeout is a <see cref="TimeProvider"/> timer that posts
/// into the same mailbox, so a test advances a manual clock and fires it exactly when it chooses.
/// </para>
/// </remarks>
internal sealed partial class PhoneCoordinator : IAsyncDisposable
{
    private readonly IPhoneProvider _provider;
    private readonly IAudioDeviceProvider? _audioDevices;
    private readonly CoordinatorOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    private readonly Channel<CoreMessage> _mailbox;
    private Task _tones = Task.CompletedTask;
    private Task _mutes = Task.CompletedTask;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventJournal _journal;
    private readonly LineTable _lines;
    private readonly PhoneMetrics _metrics;

    private readonly Dictionary<CallId, CallEntry> _calls = [];
    private readonly Dictionary<string, CallId> _byProviderCallId = new(StringComparer.Ordinal);
    private readonly Dictionary<CallToken, CallId> _byToken = [];
    private readonly Dictionary<AccountId, RegistrationSnapshot> _registrations = [];
    private readonly Dictionary<long, PendingOperation> _pending = [];
    // Concurrent because it is not loop-only: StopAsync disposes these from whichever thread is
    // shutting the phone down, while the loop may still be arming one.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ITimer> _timers = new();
    private readonly Dictionary<long, Action> _scheduled = [];

    private Task? _loop;
    private Task? _pump;
    private long _nextOperationId;
    private long _nextTimerId;
    private long _expectedProviderSequence = 1;
    private bool _isMuted;
    private bool _doNotDisturb;
    private int _missedWhileDoNotDisturb;
    private IReadOnlyList<AudioDevice> _knownDevices = [];
    private EffectiveAudioDevices _effectiveDevices = new(null, null, null);

    /// <summary>
    /// The ringer the agent chose, held here rather than in the provider.
    /// </summary>
    /// <remarks>
    /// In memory only, like do-not-disturb: the app re-asserts it on reconnect and the runtime
    /// keeps no database (D-4, D-6).
    /// </remarks>
    private string? _ringDeviceId;
    private volatile PhoneSnapshot _snapshot;
    private int _stopped;

    /// <summary>Creates a coordinator over a provider.</summary>
    /// <param name="provider">The provider to drive.</param>
    /// <param name="hostInstanceId">Identifies this run of the phone.</param>
    /// <param name="options">Policy and deadlines.</param>
    /// <param name="timeProvider">The clock. Tests supply a manual one.</param>
    /// <param name="audioDevices">Device management, when the provider offers it.</param>
    /// <param name="logger">Where to log.</param>
    public PhoneCoordinator(
        IPhoneProvider provider,
        HostInstanceId hostInstanceId,
        CoordinatorOptions? options = null,
        TimeProvider? timeProvider = null,
        IAudioDeviceProvider? audioDevices = null,
        ILogger<PhoneCoordinator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        _provider = provider;
        _audioDevices = audioDevices ?? provider as IAudioDeviceProvider;
        _options = options ?? new CoordinatorOptions();
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<PhoneCoordinator>.Instance;

        _journal = new EventJournal(hostInstanceId, _options.JournalCapacity);
        _lines = new LineTable(_options.Lines.MaximumCalls);
        _metrics = new PhoneMetrics(() => _snapshot?.Calls.Count(call => !call.IsTerminal) ?? 0);

        _mailbox = Channel.CreateBounded<CoreMessage>(new BoundedChannelOptions(_options.MailboxCapacity)
        {
            SingleReader = true,
            SingleWriter = false,

            // Not DropWrite: with that, TryWrite reports success for a message it threw away.
            FullMode = BoundedChannelFullMode.Wait,
        });

        _snapshot = BuildSnapshot();
    }

    /// <summary>
    /// Raised for every event the runtime asserts, on the coordinator's loop.
    /// </summary>
    /// <remarks>
    /// A handler must not block. Blocking here stalls the telephone. The phone's handler writes to
    /// per-client bounded queues and returns.
    /// </remarks>
    public event EventHandler<PhoneEvent>? EventEmitted;

    /// <summary>The authoritative state. Safe to read from any thread.</summary>
    public PhoneSnapshot CurrentSnapshot => _snapshot;

    /// <summary>The event journal, for serving reconnecting clients.</summary>
    public EventJournal Journal => _journal;

    /// <summary>The provider's capabilities.</summary>
    public ProviderCapabilities Capabilities => _provider.Capabilities;

    /// <summary>The runtime's metric instruments.</summary>
    public PhoneMetrics Metrics => _metrics;

    /// <summary>
    /// The audio devices the provider can currently see.
    /// </summary>
    /// <remarks>
    /// Kept here rather than in the snapshot because the list is long, changes for reasons that
    /// have nothing to do with a call, and is only wanted when somebody opens a settings screen.
    /// The snapshot carries which devices are <em>in effect</em>, which is what a call depends on.
    /// </remarks>
    public IReadOnlyList<AudioDevice> AvailableDevices => _knownDevices;

    /// <summary>
    /// Starts the provider and the coordinator's loop.
    /// </summary>
    /// <remarks>
    /// Fails fast when the provider cannot satisfy the required baseline or cannot carry as many
    /// calls as there are lines. A phone that starts and then cannot hold a call is worse than one
    /// that refuses to start.
    /// </remarks>
    /// <param name="startOptions">How to start the provider.</param>
    /// <param name="cancellationToken">Abandons the attempt.</param>
    /// <returns>A task that completes when the coordinator is running.</returns>
    /// <exception cref="InvalidOperationException">The provider lacks a required capability.</exception>
    public async Task StartAsync(ProviderStartOptions startOptions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startOptions);

        var missing = _provider.Capabilities.MissingFrom(PhoneFeatureSets.RequiredBaseline);
        if (missing != PhoneFeatures.None)
        {
            throw new InvalidOperationException(
                $"Provider '{_provider.ProviderName}' cannot be used: it lacks {missing}.");
        }

        if (_provider.Capabilities.MaxConcurrentCalls < _options.Lines.MaximumCalls)
        {
            throw new InvalidOperationException(
                $"Provider '{_provider.ProviderName}' supports {_provider.Capabilities.MaxConcurrentCalls} " +
                $"concurrent calls but {_options.Lines.MaximumCalls} lines are configured.");
        }

        await _provider.StartAsync(startOptions, cancellationToken).ConfigureAwait(false);

        _loop = Task.Run(() => RunLoopAsync(_shutdown.Token), CancellationToken.None);
        _pump = Task.Run(() => PumpProviderEventsAsync(_shutdown.Token), CancellationToken.None);

        // Ask once at startup. Without this the device list is empty until the provider volunteers
        // a change — and providers that never push one leave it empty forever, which makes the
        // whole of device handling look present and be absent.
        await RefreshAudioDevicesAsync(cancellationToken).ConfigureAwait(false);

        CoreLog.Started(_logger, _provider.ProviderName, _provider.ProviderVersion, _lines.Count);
    }

    /// <summary>
    /// Submits a command and returns once it has been validated and dispatched.
    /// </summary>
    /// <remarks>
    /// Acceptance is not completion. The returned result says the command was understood and sent,
    /// not that the telephony operation succeeded.
    /// </remarks>
    /// <param name="command">The command to submit.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the command was accepted.</returns>
    public async Task<CommandResult> SubmitAsync(PhoneCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var submittedAt = _time.GetTimestamp();

        if (!Post(new SubmitCommandMessage(command, completion)))
        {
            return CommandResult.Rejected(
                command.Id,
                PhoneFailure.Create(PhoneFailureReason.ProviderFault, "The phone runtime is not accepting commands."));
        }

        using var registration = cancellationToken.Register(
            static state => ((TaskCompletionSource<CommandResult>)state!).TrySetCanceled(),
            completion);

        var result = await completion.Task.ConfigureAwait(false);

        _metrics.CommandCompleted(
            _time.GetElapsedTime(submittedAt),
            command.GetType().Name,
            result.Outcome);

        return result;
    }

    /// <summary>Stops the coordinator and the provider. Idempotent.</summary>
    /// <param name="cancellationToken">Abandons the attempt.</param>
    /// <returns>A task that completes when everything has stopped.</returns>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
        {
            return;
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);
        _mailbox.Writer.TryComplete();

        foreach (var timer in _timers.Values)
        {
            timer.Dispose();
        }

        _timers.Clear();
        _scheduled.Clear();

        if (_pump is not null)
        {
            await SuppressCancellation(_pump).ConfigureAwait(false);
        }

        if (_loop is not null)
        {
            await SuppressCancellation(_loop).ConfigureAwait(false);
        }

        await _provider.StopAsync(cancellationToken).ConfigureAwait(false);

        CoreLog.Stopped(_logger);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await _provider.DisposeAsync().ConfigureAwait(false);
        _metrics.Dispose();
        _shutdown.Dispose();
    }

    private static async Task SuppressCancellation(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    /// <summary>
    /// Reads the provider's devices and publishes them, along with what is in effect.
    /// </summary>
    /// <remarks>
    /// Called at startup and whenever the phone polls. The product requires device-change
    /// events, and no surveyed commercial stack pushes them, so somebody has to ask.
    /// </remarks>
    public async Task RefreshAudioDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (_audioDevices is null)
        {
            return;
        }

        try
        {
            var devices = await _audioDevices.GetDevicesAsync(cancellationToken).ConfigureAwait(false);
            var effective = await _audioDevices.GetEffectiveDevicesAsync(cancellationToken).ConfigureAwait(false);

            // Completed by the loop, not by the post. Returning as soon as the message was queued
            // would let a caller read the device list before it had been applied — which is exactly
            // what the phone does immediately after awaiting this.
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            if (!Post(new AudioDevicesRefreshedMessage(devices, effective, applied)))
            {
                return;
            }

            await applied.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception exception)
        {
            CoreLog.ProviderCallThrew(_logger, CallOperation.None, exception);
        }
    }

    private bool Post(CoreMessage message)
    {
        if (_mailbox.Writer.TryWrite(message))
        {
            return true;
        }

        CoreLog.MailboxFull(_logger);
        return false;
    }

    /// <summary>
    /// Posts something the runtime itself must act on, waiting for room when the mailbox is full.
    /// </summary>
    /// <remarks>
    /// A command can be refused, and the caller told. A hang-up, a deadline or a timer cannot:
    /// losing one leaves a call on the screen forever. The loop never waits for these, so waiting
    /// for the loop cannot deadlock.
    /// </remarks>
    private async Task PostWhenRoomAsync(CoreMessage message)
    {
        if (_mailbox.Writer.TryWrite(message))
        {
            return;
        }

        try
        {
            await _mailbox.Writer.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            // Shutting down.
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _mailbox.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                // One fault, such as an app's event handler that throws, must not stop the phone for good.
                try
                {
                    Dispatch(message);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    CoreLog.DispatchFailed(_logger, message.GetType().Name, exception);

                    if (message is SubmitCommandMessage submit)
                    {
                        submit.Completion.TrySetResult(CommandResult.Rejected(
                            submit.Command.Id, PhoneFailure.Create(PhoneFailureReason.ProviderFault, "The phone could not do that.")));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
    }

    private async Task PumpProviderEventsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var providerEvent in _provider.ReadEventsAsync(cancellationToken).ConfigureAwait(false))
            {
                await PostWhenRoomAsync(new ProviderEventMessage(providerEvent)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        catch (Exception exception)
        {
            CoreLog.EventPumpFaulted(_logger, exception);
        }
    }

    private void Dispatch(CoreMessage message)
    {
        switch (message)
        {
            case SubmitCommandMessage submit:
                HandleCommand(submit);
                break;

            case ProviderEventMessage providerEvent:
                HandleProviderEvent(providerEvent.Event);
                break;

            case ProviderCallCompletedMessage completed:
                HandleProviderCallCompleted(completed);
                break;

            case DeadlineElapsedMessage deadline:
                HandleDeadlineElapsed(deadline.OperationId);
                break;

            case TimerElapsedMessage elapsed:
                HandleTimerElapsed(elapsed.Id);
                break;

            case AudioDevicesRefreshedMessage refreshed:
                HandleAudioDevicesRefreshed(refreshed.Devices, refreshed.Effective);
                refreshed.Applied.TrySetResult();
                break;

            default:
                break;
        }
    }

    // ---------------------------------------------------------------------
    // Snapshot and events
    // ---------------------------------------------------------------------

    private PhoneSnapshot BuildSnapshot() => new(
        _journal.HostInstanceId,
        _journal.LastSequence,
        _time.GetUtcNow(),
        [.. _registrations.Values],
        _lines.ToSnapshots(id => _calls.GetValueOrDefault(id)),
        [.. _calls.Values.Select(static call => call.ToSnapshot())],
        AttendedSnapshots(),
        BlindSnapshots(),
        _isMuted,
        _doNotDisturb,
        _missedWhileDoNotDisturb,
        _wrapUp,
        _effectiveDevices);

    private void Emit(PhoneEvent @event, CommandId? causedBy = null)
    {
        var stamped = _journal.Append(@event, _time.GetUtcNow(), causedBy);
        _snapshot = BuildSnapshot();
        EventEmitted?.Invoke(this, stamped);
    }

    private void EmitCallChanged(CallEntry call, CommandId? causedBy = null) =>
        Emit(new CallChangedEvent(call.ToSnapshot()), causedBy);

    private void EmitLinesChanged(CommandId? causedBy = null)
    {
        foreach (var line in _lines.ToSnapshots(id => _calls.GetValueOrDefault(id)))
        {
            Emit(new LineChangedEvent(line), causedBy);
        }
    }

    private void EmitNotice(PhoneNoticeSeverity severity, string message, PhoneFailure? failure = null) =>
        Emit(new PhoneNoticeEvent(severity, message, failure));

    // ---------------------------------------------------------------------
    // Pending operations and deadlines
    // ---------------------------------------------------------------------

    /// <summary>
    /// Records an operation as in flight, arms its deadline, and marks the call pending.
    /// </summary>
    private PendingOperation BeginOperation(
        CallEntry call,
        CallOperation kind,
        CommandId commandId,
        TimeSpan deadline,
        Action? onConfirmed = null,
        Action<PhoneFailure>? onFailed = null,
        Action<ProviderOperationResult>? onAccepted = null)
    {
        CancelOperationFor(call);

        var operation = new PendingOperation
        {
            Id = ++_nextOperationId,
            CallId = call.Id,
            Kind = kind,
            CommandId = commandId,
            OnConfirmed = onConfirmed,
            OnFailed = onFailed,
            OnAccepted = onAccepted,
        };

        _pending[operation.Id] = operation;

        // CallOperation.None marks an operation the runtime is timing but that is already visible
        // in the call's state — dialling, for instance. Reporting it as pending as well would say
        // the same thing twice.
        if (kind != CallOperation.None)
        {
            call.PendingOperation = kind;
        }

        var id = operation.Id;
        operation.Timer = _time.CreateTimer(
            _ => _ = PostWhenRoomAsync(new DeadlineElapsedMessage(id)),
            state: null,
            deadline,
            Timeout.InfiniteTimeSpan);

        return operation;
    }

    private PendingOperation? FindOperation(CallId callId, CallOperation kind)
    {
        foreach (var operation in _pending.Values)
        {
            if (operation.CallId == callId && operation.Kind == kind)
            {
                return operation;
            }
        }

        return null;
    }

    private void CompleteOperation(PendingOperation operation)
    {
        _pending.Remove(operation.Id);

        operation.Timer?.Dispose();

        if (_calls.TryGetValue(operation.CallId, out var call) && call.PendingOperation == operation.Kind)
        {
            call.PendingOperation = CallOperation.None;
        }
    }

    private void CancelOperationFor(CallEntry call)
    {
        var existing = _pending.Values.FirstOrDefault(operation => operation.CallId == call.Id);
        if (existing is not null)
        {
            CompleteOperation(existing);
        }
    }

    private void ResolveConfirmed(CallId callId, CallOperation kind)
    {
        var operation = FindOperation(callId, kind);
        if (operation is null)
        {
            return;
        }

        SettleOperation(operation);
        operation.OnConfirmed?.Invoke();
    }

    private void ResolveFailed(CallId callId, CallOperation kind, PhoneFailure failure)
    {
        var operation = FindOperation(callId, kind);
        if (operation is null)
        {
            return;
        }

        SettleOperation(operation);
        operation.OnFailed?.Invoke(failure);
    }

    /// <summary>Completes an operation and reports the call without it.</summary>
    /// <remarks>
    /// Reported before anything that follows from the outcome. Otherwise the last thing a consumer
    /// hears about the call is that an operation is pending, and it waits for that forever.
    /// </remarks>
    private void SettleOperation(PendingOperation operation)
    {
        CompleteOperation(operation);

        if (operation.Kind != CallOperation.None && _calls.TryGetValue(operation.CallId, out var call))
        {
            EmitCallChanged(call);
        }
    }

    private void HandleDeadlineElapsed(long operationId)
    {
        if (!_pending.TryGetValue(operationId, out var operation))
        {
            return;
        }

        CoreLog.OperationTimedOut(_logger, operation.Kind, operation.CallId);
        CompleteOperation(operation);
        _metrics.OperationFailed(operation.Kind, PhoneFailureReason.OperationTimedOut);

        var failure = PhoneFailure.Create(
            PhoneFailureReason.OperationTimedOut,
            $"The provider did not confirm {operation.Kind} within the configured deadline.");

        if (_calls.TryGetValue(operation.CallId, out var call))
        {
            EmitCallChanged(call);
        }

        operation.OnFailed?.Invoke(failure);
    }

    /// <summary>
    /// Runs an action once, on the clock, and disposes the timer afterwards.
    /// </summary>
    /// <remarks>
    /// A one-shot timer that is kept in <c>_timers</c> until shutdown is a slow leak: one per ended
    /// call, held for the life of a phone that is meant to run for days. This holds the timer only
    /// while it is pending.
    /// </remarks>
    private void ScheduleOnce(TimeSpan delay, Action action)
    {
        var id = ++_nextTimerId;
        _scheduled[id] = action;

        // The callback only posts. Running the action there — or tidying the timer list there —
        // would touch loop-owned state from whatever thread the clock fired on, which is the one
        // rule this whole design exists to keep.
        var timer = _time.CreateTimer(
            _ => _ = PostWhenRoomAsync(new TimerElapsedMessage(id)),
            state: null,
            delay,
            Timeout.InfiniteTimeSpan);

        _timers[id] = timer;
    }

    /// <summary>
    /// How many one-shot timers are still pending.
    /// </summary>
    /// <remarks>
    /// Diagnostic. A phone that runs for days accumulating one timer per ended call is a slow leak,
    /// and this is what makes that observable without reaching into private state.
    /// </remarks>
    public int PendingTimerCount => _timers.Count;

    private void HandleTimerElapsed(long id)
    {
        if (_timers.TryRemove(id, out var timer))
        {
            timer.Dispose();
        }

        if (_scheduled.Remove(id, out var action))
        {
            action();
        }
    }

    /// <summary>
    /// Sends an operation to the provider without blocking the loop, and routes the outcome back
    /// into the mailbox.
    /// </summary>
    private void DispatchToProvider(long operationId, CallOperation kind, Func<CancellationToken, Task<ProviderOperationResult>> call)
    {
        var token = _shutdown.Token;

        _ = Task.Run(
            async () =>
            {
                ProviderOperationResult result;

                try
                {
                    result = await call(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    result = ProviderOperationResult.Refused(
                        PhoneFailureReason.Cancelled, "The runtime is shutting down.");
                }
                catch (Exception exception)
                {
                    CoreLog.ProviderCallThrew(_logger, kind, exception);
                    result = ProviderOperationResult.Refused(
                        PhoneFailureReason.ProviderFault, exception.Message);
                }

                await PostWhenRoomAsync(new ProviderCallCompletedMessage(operationId, result)).ConfigureAwait(false);
            },
            CancellationToken.None);
    }

    private void HandleProviderCallCompleted(ProviderCallCompletedMessage message)
    {
        if (!_pending.TryGetValue(message.OperationId, out var operation))
        {
            return;
        }

        // Acceptance changes nothing; the confirming event still has to arrive. Only a refusal
        // resolves the operation here.
        if (message.Result.Accepted)
        {
            operation.OnAccepted?.Invoke(message.Result);
            return;
        }

        CompleteOperation(operation);

        var failure = message.Result.Failure
            ?? PhoneFailure.Create(PhoneFailureReason.ProviderFault, "The provider refused the operation.");

        _metrics.OperationFailed(operation.Kind, failure.Reason);

        if (_calls.TryGetValue(operation.CallId, out var call))
        {
            EmitCallChanged(call);
        }

        operation.OnFailed?.Invoke(failure);
    }

    // ---------------------------------------------------------------------
    // Audio ownership
    // ---------------------------------------------------------------------

    private CallEntry? AudioOwner() =>
        _calls.Values.FirstOrDefault(static call => call.OwnsLocalAudio);

    /// <summary>
    /// Moves local audio to one call, or to none.
    /// </summary>
    /// <remarks>
    /// The one place ownership changes, so the invariant that at most one call owns the microphone
    /// and speaker is structural rather than something every call site has to remember.
    /// </remarks>
    private void SetAudioOwner(CallEntry? owner)
    {
        // Release before acquiring, in two passes. Doing it in one would emit an event in which
        // the old owner and the new owner both hold the devices — and a consumer rendering per
        // event would see two live calls, which is the bridge this invariant exists to forbid.
        // Passing through "nobody has the microphone" is momentary and true.
        foreach (var call in _calls.Values)
        {
            if (call.OwnsLocalAudio && (owner is null || call.Id != owner.Id))
            {
                call.OwnsLocalAudio = false;
                EmitCallChanged(call);
            }
        }

        if (owner is not null && !owner.OwnsLocalAudio)
        {
            owner.OwnsLocalAudio = true;
            EmitCallChanged(owner);

            // Mute is a property of the phone but every provider applies it per call, so it has to
            // follow the microphone. Without this, muting while idle and then answering leaves the
            // snapshot saying muted and the microphone live.
            ApplyMuteTo(owner);
        }
    }

    /// <summary>Tells the provider the current mute setting for whichever call holds the devices.</summary>
    private void ApplyMuteTo(CallEntry call)
    {
        if (call.ProviderCallId is not { } providerCallId)
        {
            return;
        }

        SendMute(providerCallId, _isMuted ? MuteDirections.Outgoing : MuteDirections.None);
    }

    private void SendMute(ProviderCallId providerCallId, MuteDirections directions)
    {
        _mutes = InOrder(
            _mutes,
            async () =>
            {
                try
                {
                    await _provider.SetMuteAsync(providerCallId, directions, _shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Shutting down.
                }
                catch (Exception exception)
                {
                    CoreLog.ProviderCallThrew(_logger, CallOperation.None, exception);
                }
            });
    }

    /// <summary>Runs provider work away from the loop, but not before the work asked for earlier.</summary>
    /// <remarks>
    /// Started separately, two digits of a PIN can change places, and an unmute can overtake the
    /// mute that came after it. The work must handle its own failures, or nothing would follow it.
    /// </remarks>
    private static Task InOrder(Task earlier, Func<Task> work) => Task.Run(
        async () =>
        {
            await earlier.ConfigureAwait(false);
            await work().ConfigureAwait(false);
        },
        CancellationToken.None);


    private sealed record PendingOperation
    {
        public required long Id { get; init; }

        public required CallId CallId { get; init; }

        public required CallOperation Kind { get; init; }

        public required CommandId CommandId { get; init; }

        public ITimer? Timer { get; set; }

        /// <summary>
        /// Runs on the loop when the provider accepts the request. Acceptance is not completion,
        /// so this does not resolve the operation — it exists for the one case that needs the
        /// accepted result itself, binding a provider's identifier to an outbound call.
        /// </summary>
        public Action<ProviderOperationResult>? OnAccepted { get; init; }

        /// <summary>Runs on the loop when the provider confirms the operation.</summary>
        public Action? OnConfirmed { get; set; }

        /// <summary>Runs on the loop when the operation fails or times out.</summary>
        public Action<PhoneFailure>? OnFailed { get; set; }
    }

    private abstract record CoreMessage;

    private sealed record SubmitCommandMessage(
        PhoneCommand Command,
        TaskCompletionSource<CommandResult> Completion) : CoreMessage;

    private sealed record ProviderEventMessage(ProviderEvent Event) : CoreMessage;

    private sealed record ProviderCallCompletedMessage(long OperationId, ProviderOperationResult Result) : CoreMessage;

    private sealed record DeadlineElapsedMessage(long OperationId) : CoreMessage;

    private sealed record TimerElapsedMessage(long Id) : CoreMessage;

    private sealed record AudioDevicesRefreshedMessage(
        IReadOnlyList<AudioDevice> Devices,
        EffectiveAudioDevices Effective,
        TaskCompletionSource Applied) : CoreMessage;
}
