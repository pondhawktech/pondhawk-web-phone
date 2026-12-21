// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Globalization;
using System.Threading.Channels;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// A deterministic telephony stack that exists only in memory.
/// </summary>
/// <remarks>
/// <para>
/// A production-quality test asset, not a mock. It has no network, no media and no timing of its
/// own beyond an injected <see cref="TimeProvider"/> — so a test using a manual clock is exactly
/// reproducible, and never sleeps.
/// </para>
/// <para>
/// The division of responsibility mirrors reality. Anything the local endpoint does — hold,
/// resume, answer, hang up — confirms itself. Anything the far end does is driven explicitly
/// through this class's controller methods, because in reality it is driven by a person who could
/// do it at any moment, including the worst one.
/// </para>
/// <para>
/// It is also deliberately capable of misbehaving. <see cref="ArmFault"/>,
/// <see cref="EmitDuplicateOfLastEvent"/> and <see cref="EmitStaleEvent"/> exist so the runtime's
/// claim that provider events are untrusted input can be tested rather than asserted.
/// </para>
/// </remarks>
internal sealed partial class SimulationPhoneProvider : IPhoneProvider, IAudioDeviceProvider
{
    private readonly SimulationOptions _options;
    private readonly TimeProvider _time;
    private readonly Channel<ProviderEvent> _events;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SimulatedCall> _calls = new(StringComparer.Ordinal);
    private readonly List<SimulatedFault> _faults = [];
    private readonly Dictionary<AccountId, ProviderRegistrationOptions> _logins = [];
    private readonly List<ITimer> _timers = [];
    private readonly List<SimulationHistoryEntry> _history = [];

    private long _nextSequence;
    private long _nextCallId;
    private ProviderEvent? _lastEvent;
    private IReadOnlyList<AudioDevice> _devices;
    private AudioDeviceSelection _selection = new(null, null, null);
    private bool _networkAvailable = true;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates a simulated provider.</summary>
    /// <param name="options">How it should behave.</param>
    /// <param name="timeProvider">The clock. Tests supply a manual one.</param>
    public SimulationPhoneProvider(SimulationOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new SimulationOptions();
        _time = timeProvider ?? TimeProvider.System;
        _devices = _options.InitialDevices;

        _events = Channel.CreateBounded<ProviderEvent>(new BoundedChannelOptions(1024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite,
        });
    }

    /// <inheritdoc />
    public string ProviderName => "simulation";

    /// <inheritdoc />
    public Version ProviderVersion => new(1, 0, 0);

    /// <inheritdoc />
    public ProviderCapabilities Capabilities => _options.Capabilities;

    /// <summary>Everything this provider was asked to do and everything it reported, in order.</summary>
    public IReadOnlyList<SimulationHistoryEntry> History
    {
        get
        {
            lock (_gate)
            {
                return [.. _history];
            }
        }
    }

    // ---------------------------------------------------------------------
    // Lifecycle
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public Task StartAsync(ProviderStartOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_started)
            {
                throw new InvalidOperationException("The simulated provider has already been started.");
            }

            _started = true;
        }

        Record("Start", null);
        Emit(new ProviderStartedEvent());
        StartScenario();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_started)
            {
                return Task.CompletedTask;
            }

            _started = false;

            foreach (var timer in _timers)
            {
                timer.Dispose();
            }

            _timers.Clear();
        }

        Record("Stop", null);
        Emit(new ProviderStoppedEvent(null));
        _events.Writer.TryComplete();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;

        lock (_gate)
        {
            _started = false;

            foreach (var timer in _timers)
            {
                timer.Dispose();
            }

            _timers.Clear();
        }

        // Nothing may be raised after disposal.
        _events.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ProviderEvent> ReadEventsAsync(CancellationToken cancellationToken) =>
        _events.Reader.ReadAllAsync(cancellationToken);

    // ---------------------------------------------------------------------
    // Registration
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public Task<ProviderOperationResult> RegisterAsync(
        AccountId accountId,
        ProviderRegistrationOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        Record("Register", null, accountId.Value);

        lock (_gate)
        {
            _logins[accountId] = options;
        }

        if (TryFault(SimulatedOperation.Register, out var fault))
        {
            if (fault.Kind == SimulatedFaultKind.Refuse)
            {
                EmitRegistration(accountId, RegistrationState.Failed, Failure(fault.Reason, "Registration refused."));
                return Task.FromResult(ProviderOperationResult.Refused(fault.Reason, "Registration refused."));
            }

            if (fault.Kind == SimulatedFaultKind.AcceptAndNeverConfirm)
            {
                return Task.FromResult(ProviderOperationResult.Success());
            }
        }

        if (!_networkAvailable)
        {
            EmitRegistration(
                accountId,
                RegistrationState.Retrying,
                Failure(PhoneFailureReason.NetworkUnavailable, "The network is unavailable."));

            return Task.FromResult(ProviderOperationResult.Success());
        }

        if (TryScenarioRegistration(accountId))
        {
            return Task.FromResult(ProviderOperationResult.Success());
        }

        AfterOperationDelay(() => EmitRegistration(accountId, RegistrationState.Registered, null));
        return Task.FromResult(ProviderOperationResult.Success());
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> UnregisterAsync(AccountId accountId, CancellationToken cancellationToken)
    {
        Record("Unregister", null, accountId.Value);
        AfterOperationDelay(() => EmitRegistration(accountId, RegistrationState.Unregistered, null));
        return Task.FromResult(ProviderOperationResult.Success());
    }

    // ---------------------------------------------------------------------
    // Calls
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public Task<ProviderOperationResult<ProviderCallId>> MakeCallAsync(
        AccountId accountId,
        string destination,
        CallToken token,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        Record("MakeCall", null, destination);

        if (TryFault(SimulatedOperation.MakeCall, out var fault) && fault.Kind == SimulatedFaultKind.Refuse)
        {
            return Task.FromResult(
                ProviderOperationResult.Refused<ProviderCallId>(Failure(fault.Reason, "The call was refused.")));
        }

        if (!_networkAvailable)
        {
            return Task.FromResult(ProviderOperationResult.Refused<ProviderCallId>(
                Failure(PhoneFailureReason.NetworkUnavailable, "The network is unavailable.")));
        }

        // A scenario describes how the far end answers this destination. Without one, or without a
        // rule for it, the ordinary behaviour applies.
        if (TryScenarioDial(accountId, destination, token) is { } scripted)
        {
            return Task.FromResult(scripted);
        }

        var call = NewCall(accountId, destination, token, CallState.OutgoingDialing);

        AfterOperationDelay(() => EmitCallState(call, CallState.OutgoingRinging));

        return Task.FromResult(ProviderOperationResult.Success(call.Id));
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> AnswerAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Answer, "Answer", call =>
        {
            EmitCallState(call, CallState.Connecting);
            EmitCallState(call, CallState.Connected);
        });

    /// <inheritdoc />
    public Task<ProviderOperationResult> RejectAsync(
        ProviderCallId callId,
        RejectReason reason,
        CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Reject, $"Reject({reason})", call =>
            EmitTerminated(call, CallDisposition.Rejected, null));

    /// <inheritdoc />
    public Task<ProviderOperationResult> HangUpAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.HangUp, "HangUp", call =>
            EmitTerminated(call, CallDisposition.LocalHangUp, null));

    /// <inheritdoc />
    public Task<ProviderOperationResult> HoldAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Hold, "Hold", call =>
            EmitHold(call, call.HoldState | HoldState.LocalHeld));

    /// <inheritdoc />
    public Task<ProviderOperationResult> ResumeAsync(ProviderCallId callId, CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Resume, "Resume", call =>
            EmitHold(call, call.HoldState & ~HoldState.LocalHeld));

    /// <inheritdoc />
    public Task<ProviderOperationResult> SetMuteAsync(
        ProviderCallId callId,
        MuteDirections directions,
        CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Mute, $"Mute({directions})", call => call.Muted = directions);

    /// <inheritdoc />
    public Task<ProviderOperationResult> SendDtmfAsync(
        ProviderCallId callId,
        DtmfRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var described = request.Duration is { } duration
            ? $"Dtmf({request.Digit}, {duration.TotalMilliseconds:F0}ms)"
            : $"Dtmf({request.Digit})";

        return LocalOperation(callId, SimulatedOperation.Dtmf, described, call =>
            call.DtmfSent.Add(request));
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> SetRecordingAsync(
        ProviderCallId callId,
        bool enabled,
        CancellationToken cancellationToken) =>
        LocalOperation(callId, SimulatedOperation.Record, $"Record({(enabled ? "on" : "off")})", call =>
        {
            call.HasRecording |= enabled;
            EmitRecording(
                call, enabled ? RecordingState.Recording : call.HasRecording ? RecordingState.Paused : RecordingState.Ready);
        });

    /// <inheritdoc />
    public Task<ProviderOperationResult> BlindTransferAsync(
        ProviderCallId callId,
        string destination,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        return TransferOperation(
            callId,
            SimulatedOperation.BlindTransfer,
            $"BlindTransfer({destination})",
            call =>
            {
                // The far end accepted the referral and is now trying the destination. A real
                // stack reports these; the runtime treats them as enrichment it must not depend on.
                EmitTransfer(call, TransferProgress.Accepted, null);
                EmitTransfer(call, TransferProgress.Trying, null);
                EmitTransfer(call, TransferProgress.Succeeded, null);

                // Only now does the call leave: the original caller stays visible until the
                // provider says the transfer landed.
                EmitTerminated(call, CallDisposition.BlindTransferred, null);
            });
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> AttendedTransferAsync(
        ProviderCallId originalCallId,
        ProviderCallId consultationCallId,
        string destination,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        var consultation = Find(consultationCallId);

        if (consultation is null)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.NotFound, $"No such consultation call '{consultationCallId}'."));
        }

        if (consultation.State != CallState.Connected)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.InvalidState,
                "A consultation call must be connected before the transfer can complete."));
        }

        return TransferOperation(
            originalCallId,
            SimulatedOperation.AttendedTransfer,
            $"AttendedTransfer({destination})",
            original =>
            {
                EmitTransfer(original, TransferProgress.Accepted, null);
                EmitTransfer(original, TransferProgress.Succeeded, null);

                // Both local appearances clear once the two parties are joined to each other.
                EmitTerminated(original, CallDisposition.AttendedTransferred, null);
                EmitTerminated(consultation, CallDisposition.AttendedTransferred, null);
            });
    }

    // ---------------------------------------------------------------------
    // Audio devices
    // ---------------------------------------------------------------------

    /// <inheritdoc />
    public Task<IReadOnlyList<AudioDevice>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_devices);
        }
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> SelectDevicesAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        Record("SelectDevices", null, null);

        if (TryFault(SimulatedOperation.SelectDevices, out var fault) && fault.Kind == SimulatedFaultKind.Refuse)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                Failure(fault.Reason, "The device selection was refused.")));
        }

        lock (_gate)
        {
            var unknown = new[] { selection.InputDeviceId, selection.OutputDeviceId, selection.RingDeviceId }
                .Where(id => id is not null)
                .FirstOrDefault(id => !_devices.Any(device => string.Equals(device.Id, id, StringComparison.Ordinal)));

            if (unknown is not null)
            {
                return Task.FromResult(ProviderOperationResult.Refused(
                    PhoneFailureReason.AudioDeviceUnavailable, $"No such device '{unknown}'."));
            }

            _selection = new AudioDeviceSelection(
                selection.InputDeviceId ?? _selection.InputDeviceId,
                selection.OutputDeviceId ?? _selection.OutputDeviceId,
                selection.RingDeviceId ?? _selection.RingDeviceId);
        }

        Emit(new ProviderAudioRouteChangedEvent(_selection, null));
        return Task.FromResult(ProviderOperationResult.Success());
    }

    /// <inheritdoc />
    public Task<EffectiveAudioDevices> GetEffectiveDevicesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            AudioDevice? Find(string? id) =>
                id is null ? null : _devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));

            return Task.FromResult(new EffectiveAudioDevices(
                Find(_selection.InputDeviceId),
                Find(_selection.OutputDeviceId),
                Find(_selection.RingDeviceId)));
        }
    }

    // ---------------------------------------------------------------------
    // Internals
    // ---------------------------------------------------------------------

    private SimulatedCall NewCall(AccountId accountId, string destination, CallToken? token, CallState state)
    {
        lock (_gate)
        {
            var id = new ProviderCallId(
                "sim-" + (++_nextCallId).ToString(CultureInfo.InvariantCulture));

            var call = new SimulatedCall
            {
                Id = id,
                AccountId = accountId,
                Token = token,
                RemoteParty = new RemoteParty(destination, null, null),
                State = state,
            };

            _calls[id.Value] = call;
            return call;
        }
    }

    private SimulatedCall? Find(ProviderCallId callId)
    {
        lock (_gate)
        {
            return _calls.GetValueOrDefault(callId.Value);
        }
    }

    private Task<ProviderOperationResult> LocalOperation(
        ProviderCallId callId,
        SimulatedOperation operation,
        string description,
        Action<SimulatedCall> confirm)
    {
        Record(description, callId, null);

        var call = Find(callId);
        if (call is null)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.NotFound, $"No such call '{callId}'."));
        }

        if (TryFault(operation, out var fault))
        {
            switch (fault.Kind)
            {
                case SimulatedFaultKind.Refuse:
                    return Task.FromResult(ProviderOperationResult.Refused(
                        Failure(fault.Reason, $"{operation} refused.")));

                case SimulatedFaultKind.AcceptAndNeverConfirm:
                    // Accepted and then silent, so the runtime's own deadline has to fire. This is
                    // the shape of a stack that has wedged, which is more common than one that
                    // returns an error.
                    return Task.FromResult(ProviderOperationResult.Success());

                case SimulatedFaultKind.Delay:
                    Schedule(fault.Delay, () => confirm(call));
                    return Task.FromResult(ProviderOperationResult.Success());

                default:
                    break;
            }
        }

        if (_options.AutoConfirmLocalOperations)
        {
            AfterOperationDelay(() => confirm(call));
        }

        return Task.FromResult(ProviderOperationResult.Success());
    }

    /// <summary>
    /// A transfer: accepted synchronously, with its outcome reported as events afterwards.
    /// </summary>
    /// <remarks>
    /// Unlike a hold, a transfer's outcome genuinely depends on the far end, so every fault kind is
    /// meaningful here — including accept-then-fail, which is the shape a real transfer fails in
    /// once the runtime has already told the agent it is under way.
    /// </remarks>
    private Task<ProviderOperationResult> TransferOperation(
        ProviderCallId callId,
        SimulatedOperation operation,
        string description,
        Action<SimulatedCall> succeed)
    {
        Record(description, callId, null);

        var call = Find(callId);
        if (call is null)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.NotFound, $"No such call '{callId}'."));
        }

        if (!_networkAvailable)
        {
            return Task.FromResult(ProviderOperationResult.Refused(
                PhoneFailureReason.NetworkUnavailable, "The network is unavailable."));
        }

        if (TryFault(operation, out var fault))
        {
            switch (fault.Kind)
            {
                case SimulatedFaultKind.Refuse:
                    return Task.FromResult(ProviderOperationResult.Refused(
                        Failure(fault.Reason, $"{operation} refused.")));

                case SimulatedFaultKind.AcceptAndNeverConfirm:
                    // The referral was taken and nothing ever came back, so the runtime's own
                    // deadline has to end it.
                    return Task.FromResult(ProviderOperationResult.Success());

                case SimulatedFaultKind.AcceptThenFail:
                    AfterOperationDelay(() =>
                    {
                        EmitTransfer(call, TransferProgress.Accepted, null);
                        EmitTransfer(
                            call,
                            TransferProgress.Failed,
                            Failure(fault.Reason, "The transfer destination refused."));
                    });

                    return Task.FromResult(ProviderOperationResult.Success());

                case SimulatedFaultKind.Delay:
                    Schedule(fault.Delay, () => succeed(call));
                    return Task.FromResult(ProviderOperationResult.Success());

                default:
                    break;
            }
        }

        AfterOperationDelay(() => succeed(call));
        return Task.FromResult(ProviderOperationResult.Success());
    }

    private void AfterOperationDelay(Action action)
    {
        if (_options.OperationDelay <= TimeSpan.Zero)
        {
            action();
            return;
        }

        Schedule(_options.OperationDelay, action);
    }

    private void Schedule(TimeSpan delay, Action action)
    {
        if (delay <= TimeSpan.Zero)
        {
            action();
            return;
        }

        ITimer? timer = null;
        timer = _time.CreateTimer(
            _ =>
            {
                action();

                lock (_gate)
                {
                    if (timer is not null)
                    {
                        _timers.Remove(timer);
                    }
                }

                timer?.Dispose();
            },
            state: null,
            delay,
            Timeout.InfiniteTimeSpan);

        lock (_gate)
        {
            _timers.Add(timer);
        }
    }

    private bool TryFault(SimulatedOperation operation, out SimulatedFault fault)
    {
        lock (_gate)
        {
            for (var index = 0; index < _faults.Count; index++)
            {
                if (_faults[index].Operation != operation)
                {
                    continue;
                }

                fault = _faults[index];

                if (fault.Occurrences <= 1)
                {
                    _faults.RemoveAt(index);
                }
                else
                {
                    _faults[index] = fault with { Occurrences = fault.Occurrences - 1 };
                }

                return true;
            }
        }

        fault = null!;
        return false;
    }

    private static PhoneFailure Failure(PhoneFailureReason reason, string message) =>
        PhoneFailure.Create(reason, message);

    private void Emit(ProviderEvent providerEvent)
    {
        ProviderEvent stamped;

        lock (_gate)
        {
            stamped = providerEvent with
            {
                Sequence = new ProviderEventSequence(++_nextSequence),
                Timestamp = _time.GetUtcNow(),
            };

            _lastEvent = stamped;
            _history.Add(new SimulationHistoryEntry(
                _time.GetUtcNow(),
                SimulationHistoryKind.Event,
                stamped.GetType().Name,
                stamped.CallId?.Value,
                null));
        }

        // Never blocks. A full channel drops, which is the contract every adapter must honour.
        _events.Writer.TryWrite(stamped);
    }

    private void EmitCallState(SimulatedCall call, CallState state)
    {
        call.State = state;
        call.WasConnected |= state == CallState.Connected;

        Emit(new CallStateChangedEvent(state, call.RemoteParty)
        {
            CallId = call.Id,
            Token = call.Token,
        });

        if (_options.RecordsCalls && state == CallState.Connected)
        {
            EmitRecording(call, RecordingState.Ready);
        }
    }

    private void EmitRecording(
        SimulatedCall call, RecordingState state, string? recordingId = null, PhoneFailure? failure = null) =>
        Emit(new CallRecordingChangedEvent(state, recordingId ?? call.Id.Value, failure)
        {
            CallId = call.Id,
            Token = call.Token,
        });

    private void EmitHold(SimulatedCall call, HoldState holdState)
    {
        call.HoldState = holdState;

        Emit(new CallHoldStateChangedEvent(holdState)
        {
            CallId = call.Id,
            Token = call.Token,
        });
    }

    private void EmitTransfer(SimulatedCall call, TransferProgress progress, PhoneFailure? failure) =>
        Emit(new TransferProgressEvent(progress, failure)
        {
            CallId = call.Id,
            Token = call.Token,
        });

    private void EmitTerminated(SimulatedCall call, CallDisposition disposition, PhoneFailure? failure)
    {
        call.State = failure is null ? CallState.Disconnected : CallState.Failed;

        Emit(new CallTerminatedEvent(disposition, failure, call.WasConnected ? _options.Quality : null)
        {
            CallId = call.Id,
            Token = call.Token,
        });
    }

    private void EmitRegistration(AccountId accountId, RegistrationState state, PhoneFailure? failure) =>
        Emit(new RegistrationStateChangedEvent(accountId, state, null, null, failure));

    private void Record(string what, ProviderCallId? callId = null, string? detail = null)
    {
        lock (_gate)
        {
            _history.Add(new SimulationHistoryEntry(
                _time.GetUtcNow(),
                SimulationHistoryKind.Operation,
                what,
                callId?.Value,
                detail));
        }
    }
}
