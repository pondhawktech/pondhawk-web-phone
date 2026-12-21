// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// Provider event handling. Everything here runs on the coordinator's loop, and everything here
/// treats its input as hostile.
/// </summary>
internal sealed partial class PhoneCoordinator
{
    private void HandleProviderEvent(ProviderEvent providerEvent)
    {
        if (!AcceptProviderSequence(providerEvent))
        {
            return;
        }

        switch (providerEvent)
        {
            case ProviderStartedEvent:
                break;

            case ProviderStoppedEvent stopped:
                EmitNotice(
                    stopped.Failure is null ? PhoneNoticeSeverity.Information : PhoneNoticeSeverity.Error,
                    "The telephony provider stopped.",
                    stopped.Failure);
                break;

            case RegistrationStateChangedEvent registration:
                _metrics.RegistrationSettled(registration.State);
                SetRegistration(
                    registration.AccountId,
                    registration.State,
                    identity: null,
                    registration.RetryAttempt,
                    registration.NextRetryAt,
                    registration.Failure);
                break;

            case IncomingCallEvent incoming:
                HandleIncomingCall(incoming);
                break;

            case CallStateChangedEvent stateChanged:
                HandleCallStateChanged(stateChanged);
                break;

            case CallHoldStateChangedEvent holdChanged:
                HandleCallHoldStateChanged(holdChanged);
                break;

            case CallTerminatedEvent terminated:
                HandleCallTerminated(terminated);
                break;

            case CallRecordingChangedEvent recording:
                HandleRecordingChanged(recording);
                break;

            case TransferProgressEvent progress:
                HandleTransferProgress(progress);
                break;

            case ProviderAudioDevicesChangedEvent devices:
                _knownDevices = devices.Devices;
                Emit(new AudioDevicesChangedEvent(devices.Devices));
                break;

            case ProviderAudioRouteChangedEvent route:
                _effectiveDevices = ResolveDevices(route.Selection);
                Emit(new AudioRouteChangedEvent(_effectiveDevices, route.Failure));
                break;

            case ProviderHealthChangedEvent health:
                CoreLog.ProviderHealthChanged(_logger, health.Health);
                if (health.Health != ProviderHealth.Healthy)
                {
                    EmitNotice(
                        health.Health == ProviderHealth.Faulted
                            ? PhoneNoticeSeverity.Error
                            : PhoneNoticeSeverity.Warning,
                        "The telephony provider reported a problem.",
                        health.Failure);
                }

                break;

            case ProviderDiagnosticEvent diagnostic:
                CoreLog.ProviderDiagnostic(_logger, diagnostic.Category, diagnostic.Message);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Enforces the provider's monotonic sequence contract.
    /// </summary>
    /// <remarks>
    /// A repeated or backwards sequence means the adapter violated its contract, so the event is
    /// discarded rather than applied — a duplicate hang-up applied twice would clear a line that a
    /// new call had already claimed. A forward jump means the adapter dropped events under
    /// backpressure instead of blocking the stack's thread, which is the behaviour we asked for;
    /// it is recorded and processing continues.
    /// </remarks>
    private bool AcceptProviderSequence(ProviderEvent providerEvent)
    {
        var received = providerEvent.Sequence.Value;

        if (received < _expectedProviderSequence)
        {
            CoreLog.ProviderSequenceGap(_logger, _expectedProviderSequence, received);
            return false;
        }

        if (received > _expectedProviderSequence)
        {
            CoreLog.ProviderSequenceGap(_logger, _expectedProviderSequence, received);
        }

        _expectedProviderSequence = received + 1;
        return true;
    }

    /// <summary>
    /// Publishes a fresh device list, and says so only when something actually changed.
    /// </summary>
    /// <remarks>
    /// Polling that emitted an event every time would be noise; the point is to synthesize the
    /// change events the product promises, not the polls.
    /// </remarks>
    private void HandleAudioDevicesRefreshed(IReadOnlyList<AudioDevice> devices, EffectiveAudioDevices effective)
    {
        // Compared before the new list is stored, or the comparison is against itself and no device
        // change is ever reported.
        var devicesChanged = !StructuralEquality.SequenceEquals(_knownDevices, devices);

        // Stored before the ringer is resolved, because it is resolved against this list — looking
        // the agent's choice up in the previous one would lose a ringer that has just appeared.
        _knownDevices = devices;

        var withRinger = WithRinger(effective);
        var routeChanged = _effectiveDevices != withRinger;

        _effectiveDevices = withRinger;

        if (devicesChanged)
        {
            Emit(new AudioDevicesChangedEvent(devices));
        }

        if (routeChanged)
        {
            Emit(new AudioRouteChangedEvent(withRinger, null));
        }
    }

    /// <summary>
    /// Turns a selection of device identifiers into the devices themselves.
    /// </summary>
    /// <remarks>
    /// A selected identifier that resolves to nothing is left null rather than invented. Several
    /// stacks address devices by array index, so an identifier can silently come to mean a
    /// different piece of hardware after a replug; reporting "unknown" is honest, and reporting a
    /// stale name is not.
    /// </remarks>
    private EffectiveAudioDevices ResolveDevices(AudioDeviceSelection selection)
    {
        return WithRinger(new EffectiveAudioDevices(
            Find(selection.InputDeviceId, AudioDeviceKind.Input),
            Find(selection.OutputDeviceId, AudioDeviceKind.Output),
            FindRinger(selection.RingDeviceId)));

        AudioDevice? Find(string? id, AudioDeviceKind kind) =>
            id is null
                ? null
                : _knownDevices.FirstOrDefault(device =>
                    string.Equals(device.Id, id, StringComparison.Ordinal) && device.Kind == kind);
    }

    /// <summary>
    /// Overlays the agent's chosen ringer on whatever the provider reported.
    /// </summary>
    /// <remarks>
    /// The provider's answer is authoritative for the microphone and the call speaker, because it is
    /// the one carrying that audio. It is not authoritative for the ringer: the app plays the
    /// ringtone, so the phone's record of what the agent picked is the truth, and a provider with no
    /// ring concept at all must not be able to erase it (D-6).
    /// </remarks>
    private EffectiveAudioDevices WithRinger(EffectiveAudioDevices reported) =>
        _ringDeviceId is null ? reported : reported with { RingDevice = FindRinger(_ringDeviceId) };

    /// <summary>
    /// Finds a device the app can ring on.
    /// </summary>
    /// <remarks>
    /// Matched against output devices, not against a separate ring kind. A speaker is a speaker: now
    /// that the app plays the ringtone, any output the agent can hear is a candidate, and
    /// insisting on a distinct kind would mean no provider that enumerates plain outputs could offer
    /// a ringer at all — which is every provider surveyed, including the simulation.
    /// </remarks>
    private AudioDevice? FindRinger(string? id) =>
        id is null
            ? null
            : _knownDevices.FirstOrDefault(device =>
                string.Equals(device.Id, id, StringComparison.Ordinal)
                && device.Kind is AudioDeviceKind.Output or AudioDeviceKind.RingOutput);

    /// <summary>Re-reports the route after the ringer changed, without asking the provider.</summary>
    private void RepublishAudioRoute()
    {
        var updated = WithRinger(_effectiveDevices);

        if (updated == _effectiveDevices)
        {
            return;
        }

        _effectiveDevices = updated;
        Emit(new AudioRouteChangedEvent(updated, null));
    }

    private CallEntry? Resolve(ProviderEvent providerEvent)
    {
        if (providerEvent.CallId is { } providerCallId &&
            _byProviderCallId.TryGetValue(providerCallId.Value, out var byProvider) &&
            _calls.TryGetValue(byProvider, out var call))
        {
            return call;
        }

        // An outbound call the runtime placed may receive events before the dial has returned an
        // identifier, which is exactly what the token exists for.
        if (providerEvent.Token is { } token &&
            _byToken.TryGetValue(token, out var byToken) &&
            _calls.TryGetValue(byToken, out var tokenCall))
        {
            if (providerEvent.CallId is { } late && tokenCall.ProviderCallId is null)
            {
                BindProviderCallId(tokenCall, late);
            }

            return tokenCall;
        }

        CoreLog.UnknownCall(
            _logger,
            providerEvent.GetType().Name,
            providerEvent.CallId?.Value ?? "(none)");

        return null;
    }

    // ---------------------------------------------------------------------
    // Inbound calls
    // ---------------------------------------------------------------------

    private void HandleIncomingCall(IncomingCallEvent incoming)
    {
        if (incoming.CallId is not { } providerCallId)
        {
            CoreLog.UnknownCall(_logger, nameof(IncomingCallEvent), "(none)");
            return;
        }

        if (_byProviderCallId.ContainsKey(providerCallId.Value))
        {
            // Already known. Providers repeat themselves.
            return;
        }

        var call = new CallEntry
        {
            Id = CallId.New(),
            Token = CallToken.New(),
            AccountId = incoming.AccountId,
            Direction = CallDirection.Incoming,
            StartedAt = _time.GetUtcNow(),
            RemoteParty = incoming.RemoteParty,
            State = CallState.IncomingRinging,
            Recording = new CallRecordingSnapshot(incoming.RecordingId, RecordingState.Unavailable, false, false),
        };

        _calls[call.Id] = call;
        _byToken[call.Token] = call.Id;
        _metrics.CallStarted(CallDirection.Incoming);
        BindProviderCallId(call, providerCallId);

        // Do-not-disturb is checked before line allocation: the agent has said not to be
        // interrupted, and whether a line happens to be free is beside the point.
        if (_doNotDisturb)
        {
            ApplyDoNotDisturb(call, providerCallId);
            return;
        }

        if (_wrapUp is not null)
        {
            RefuseForWrapUp(call, providerCallId);
            return;
        }

        if (!_lines.TryClaim(call.Id, IsCallTerminal, out var lineNumber, out var evicted))
        {
            ApplyThirdCallPolicy(call, providerCallId);
            return;
        }

        RemoveEvicted(evicted);

        call.LineNumber = lineNumber;
        Emit(new CallAddedEvent(call.ToSnapshot()));
        EmitLinesChanged();
    }

    /// <summary>
    /// Refuses an inbound call because the agent asked not to be interrupted, and counts it.
    /// </summary>
    /// <remarks>
    /// The call is still reported as an ordinary added-then-ended pair, so a consumer keeping its
    /// own history records it exactly like any other missed call. The runtime keeps only the
    /// count, and only for the duration of the do-not-disturb session.
    /// </remarks>
    private void ApplyDoNotDisturb(CallEntry call, ProviderCallId providerCallId)
    {
        CoreLog.RefusedDoNotDisturb(_logger, call.RemoteParty.Number);

        // Recorded without a line, so the agent can see afterwards who was turned away.
        Emit(new CallAddedEvent(call.ToSnapshot()));

        _missedWhileDoNotDisturb++;
        Emit(new DoNotDisturbChangedEvent(_doNotDisturb, _missedWhileDoNotDisturb));

        EndCall(call, CallDisposition.RefusedDoNotDisturb, failure: null);
        RefuseAtProvider(providerCallId, _options.DoNotDisturb.RefuseWith);
    }

    /// <summary>
    /// A call arriving with every line occupied is refused according to policy,
    /// and the calls already in progress are not disturbed.
    /// </summary>
    private void ApplyThirdCallPolicy(CallEntry call, ProviderCallId providerCallId)
    {
        CoreLog.RefusedNoLine(_logger, _options.Lines.ThirdCallPolicy);

        // Recorded without a line so the agent still sees that a call was missed.
        // A call may have no line; it may never have two.
        Emit(new CallAddedEvent(call.ToSnapshot()));

        if (_options.Lines.ThirdCallPolicy == ThirdCallPolicy.IgnoreAndLetProviderTimeout)
        {
            // Ignoring means leaving it alone: no rejection, and no local termination either. The
            // network decides when it has waited long enough and routes the caller elsewhere, and
            // the call stays visible here until the provider says it ended. Ending it locally would
            // be a rejection wearing a different name.
            return;
        }

        var reason = _options.Lines.ThirdCallPolicy == ThirdCallPolicy.RejectTemporarilyUnavailable
            ? RejectReason.TemporarilyUnavailable
            : RejectReason.Busy;

        EndCall(call, CallDisposition.RefusedBusy, failure: null);
        RefuseAtProvider(providerCallId, reason);
    }

    private void RefuseAtProvider(ProviderCallId providerCallId, RejectReason reason)
    {
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await _provider.RejectAsync(providerCallId, reason, _shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Shutting down.
                }
                catch (Exception exception)
                {
                    CoreLog.ProviderCallThrew(_logger, CallOperation.None, exception);
                }
            },
            CancellationToken.None);
    }

    // ---------------------------------------------------------------------
    // Call progress
    // ---------------------------------------------------------------------

    private void HandleCallStateChanged(CallStateChangedEvent stateChanged)
    {
        var call = Resolve(stateChanged);
        if (call is null)
        {
            return;
        }

        if (!CallStateMachine.CanTransition(call.State, stateChanged.State))
        {
            CoreLog.IllegalTransition(_logger, call.Id, call.State, stateChanged.State);
            return;
        }

        var previous = call.State;
        call.State = stateChanged.State;

        if (stateChanged.RemoteParty is { } party)
        {
            call.RemoteParty = party;
        }

        // An outbound call is being timed until the provider moves it out of dialling.
        if (previous == CallState.OutgoingDialing && stateChanged.State != CallState.OutgoingDialing)
        {
            ResolveConfirmed(call.Id, CallOperation.None);
        }

        if (stateChanged.State == CallState.Connected)
        {
            if (call.ConnectedAt is null)
            {
                _metrics.CallConnected(_time.GetUtcNow() - call.StartedAt);
            }

            call.ConnectedAt ??= _time.GetUtcNow();
            ResolveConfirmed(call.Id, CallOperation.Answering);

            // Take the local devices only if nothing else holds them. The second-call sequence
            // releases them when the first call's hold is confirmed, so by the time the answered
            // call connects they are free.
            if (call.HoldState == HoldState.None && AudioOwner() is null)
            {
                SetAudioOwner(call);
            }
        }

        EmitCallChanged(call);
        EmitLinesChanged();

        // After the call itself, so that whoever sees the workflow advance already sees why.
        NoteCallProgressForTransfers(call);

        if (previous != CallState.Connected && stateChanged.State == CallState.Connected)
        {
            HoldIfAnotherCallIsActive(call);
        }

        StartRecordingByItself(call);
    }

    /// <summary>
    /// Holds a call that was answered while another one already had the microphone.
    /// </summary>
    /// <remarks>
    /// Dialling and answering hold the active call first, but that cannot cover a call that was
    /// still ringing at the far end: two calls dialled and then both answered, or one answered
    /// after an incoming call was taken. Both would share one microphone. The conversation already
    /// going on wins, and the new call is muted until its hold is confirmed. If it cannot be held
    /// it is ended: losing a call is better than letting two callers hear each other's business.
    /// </remarks>
    private void HoldIfAnotherCallIsActive(CallEntry call)
    {
        if (ActiveCallToHold(call) is null || call.OwnsLocalAudio || call.HoldState.HasFlag(HoldState.LocalHeld) ||
            call.ProviderCallId is not { } providerCallId)
        {
            return;
        }

        var commandId = CommandId.New();
        SendMute(providerCallId, MuteDirections.Outgoing);

        StartHold(
            call,
            commandId,
            onFailed: failure =>
            {
                if (call.IsTerminal)
                {
                    return;
                }

                CoreLog.AutoHoldFailed(_logger, call.Id);
                EmitNotice(
                    PhoneNoticeSeverity.Warning,
                    "The second call could not be held, so it was ended.",
                    failure);
                StartHangUp(call, providerCallId, commandId);
            });
    }

    private void HandleCallHoldStateChanged(CallHoldStateChangedEvent holdChanged)
    {
        var call = Resolve(holdChanged);
        if (call is null)
        {
            return;
        }

        var wasLocallyHeld = call.HoldState.HasFlag(HoldState.LocalHeld);
        var isLocallyHeld = holdChanged.HoldState.HasFlag(HoldState.LocalHeld);

        call.HoldState = holdChanged.HoldState;

        // A held call is not listening to the microphone. Releasing the devices here rather than
        // in the command handler is what lets the second-call sequence work without either call
        // ever holding them at the same time.
        if (isLocallyHeld && call.OwnsLocalAudio)
        {
            SetAudioOwner(null);
        }

        EmitCallChanged(call);
        EmitLinesChanged();

        if (isLocallyHeld && !wasLocallyHeld)
        {
            ResolveConfirmed(call.Id, CallOperation.Holding);
        }
        else if (!isLocallyHeld && wasLocallyHeld)
        {
            ResolveConfirmed(call.Id, CallOperation.Resuming);

            if (call.State == CallState.Connected && AudioOwner() is null)
            {
                SetAudioOwner(call);
            }
        }
    }

    private void HandleCallTerminated(CallTerminatedEvent terminated)
    {
        var call = Resolve(terminated);
        if (call is null)
        {
            return;
        }

        call.Quality ??= terminated.Quality;
        EndCall(call, terminated.Disposition, terminated.Failure);
    }

    // ---------------------------------------------------------------------
    // Ending and clearing
    // ---------------------------------------------------------------------

    private bool IsCallTerminal(CallId callId) =>
        _calls.TryGetValue(callId, out var call) && call.IsTerminal;

    private void FailCall(CallEntry call, PhoneFailure failure) =>
        EndCall(call, CallDisposition.Failed, failure);

    private void EndCall(CallEntry call, CallDisposition disposition, PhoneFailure? failure)
    {
        if (call.IsTerminal)
        {
            return;
        }

        CancelOperationFor(call);
        call.Recording = call.Recording with { IsPending = false };

        // Armed before anything below can emit. Ending a call publishes several snapshots — the
        // audio release, the call itself, the line table, any transfer built on it — and each is
        // observable the moment it is emitted. Arming the retention timer afterwards leaves a
        // window in which an observer already sees a terminal call that nothing is scheduled to
        // clear. On a real clock that window closes in microseconds; on a controlled one an
        // observer can advance time inside it, and the call is then presented forever.
        //
        // The message only lands on the loop, so it cannot be processed before this turn ends,
        // and ClearTerminalCall re-checks the call is still terminal.
        var callId = call.Id;
        ScheduleOnce(_options.Lines.TerminalCallRetention, () => ClearTerminalCall(callId));

        call.State = failure is null ? CallState.Disconnected : CallState.Failed;
        call.EndedAt = _time.GetUtcNow();
        call.Failure = failure;
        call.Disposition = disposition == CallDisposition.None
            ? (failure is null ? CallDisposition.RemoteHangUp : CallDisposition.Failed)
            : disposition;

        if (call.OwnsLocalAudio)
        {
            SetAudioOwner(null);
        }

        call.HoldState = HoldState.None;

        _metrics.CallEnded(
            call.ConnectedAt is { } connectedAt ? call.EndedAt - connectedAt : null,
            call.Disposition);

        Emit(new CallEndedEvent(call.ToSnapshot()));
        EmitLinesChanged();

        // A transfer built on this call has to be told, before the line is cleared.
        NoteCallEndedForTransfers(call);

        // The call stays presented for the retention period armed above, so the agent sees how it
        // ended. A terminal call must never block a new one, so the line table can also reclaim it
        // early if a call arrives before that fires.
        //
        // Retention applies even to a call that never held a line — a third call refused as busy is
        // exactly the one an agent most needs to know arrived. Clearing it immediately would make
        // it invisible.

        StartWrapUpAfter(call);
    }

    private void ClearTerminalCall(CallId callId)
    {
        if (!_calls.TryGetValue(callId, out var call) || !call.IsTerminal)
        {
            return;
        }

        Forget(call);

        // A settled transfer keyed on a call that no longer exists would sit in every snapshot for
        // the life of the phone, growing without bound and making each re-hydration more expensive
        // than the last.
        ForgetSettledTransfers(callId);

        Emit(new CallRemovedEvent(callId));
        EmitLinesChanged();
    }

    private void RemoveEvicted(CallId? evicted)
    {
        if (evicted is not { } callId || !_calls.TryGetValue(callId, out var call))
        {
            return;
        }

        // Displaced from its line early because a new call needed the appearance.
        Forget(call);
        Emit(new CallRemovedEvent(callId));
    }

    private void Forget(CallEntry call)
    {
        _lines.Release(call.Id);
        _calls.Remove(call.Id);
        _byToken.Remove(call.Token);

        if (call.ProviderCallId is { } providerCallId)
        {
            _byProviderCallId.Remove(providerCallId.Value);
        }

        call.LineNumber = null;
    }
}
