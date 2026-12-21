// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>Command handling. Everything here runs on the coordinator's loop.</summary>
internal sealed partial class PhoneCoordinator
{
    private void HandleCommand(SubmitCommandMessage message)
    {
        var command = message.Command;

        switch (command)
        {
            case RegisterCommand register:
                HandleRegister(register, message);
                break;

            case UnregisterCommand unregister:
                HandleUnregister(unregister, message);
                break;

            case MakeCallCommand makeCall:
                HandleMakeCall(makeCall, message);
                break;

            case AnswerCallCommand answer:
                HandleAnswer(answer, message);
                break;

            case RejectCallCommand reject:
                HandleReject(reject, message);
                break;

            case HangUpCallCommand hangUp:
                HandleHangUp(hangUp, message);
                break;

            case HoldCallCommand hold:
                HandleHold(hold, message);
                break;

            case ResumeCallCommand resume:
                HandleResume(resume, message);
                break;

            case SwitchToCallCommand switchTo:
                HandleSwitchTo(switchTo, message);
                break;

            case SetMuteCommand mute:
                HandleSetMute(mute, message);
                break;

            case SetDoNotDisturbCommand doNotDisturb:
                HandleSetDoNotDisturb(doNotDisturb, message);
                break;

            case SetRecordingCommand setRecording:
                HandleSetRecording(setRecording, message);
                break;

            case EndWrapUpCommand endWrapUp:
                SetWrapUp(null, endWrapUp.Id);
                Accept(message);
                break;

            case ExtendWrapUpCommand extendWrapUp:
                HandleExtendWrapUp(extendWrapUp, message);
                break;

            case SendDtmfCommand dtmf:
                HandleSendDtmf(dtmf, message);
                break;

            case BlindTransferCommand blind:
                HandleBlindTransfer(blind, message);
                break;

            case BeginAttendedTransferCommand begin:
                HandleBeginAttendedTransfer(begin, message);
                break;

            case CompleteAttendedTransferCommand complete:
                HandleCompleteAttendedTransfer(complete, message);
                break;

            case CancelAttendedTransferCommand cancel:
                HandleCancelAttendedTransfer(cancel, message);
                break;

            case SelectAudioDevicesCommand devices:
                HandleSelectAudioDevices(devices, message);
                break;

            default:
                Reject(message, PhoneFailureReason.Unsupported, $"Unknown command {command.GetType().Name}.");
                break;
        }
    }

    private void Accept(SubmitCommandMessage message)
    {
        CoreLog.CommandAccepted(_logger, message.Command.GetType().Name, message.Command.Id);
        message.Completion.TrySetResult(CommandResult.Accepted(message.Command.Id));
    }

    private void Accept<T>(SubmitCommandMessage message, T value)
    {
        CoreLog.CommandAccepted(_logger, message.Command.GetType().Name, message.Command.Id);
        message.Completion.TrySetResult(CommandResult.Accepted(message.Command.Id, value));
    }

    private void Reject(SubmitCommandMessage message, PhoneFailureReason reason, string reasonMessage)
    {
        CoreLog.CommandRejected(_logger, message.Command.GetType().Name, message.Command.Id, reason, reasonMessage);
        message.Completion.TrySetResult(
            CommandResult.Rejected(message.Command.Id, PhoneFailure.Create(reason, reasonMessage)));
    }

    private bool TryResolveCall(SubmitCommandMessage message, CallId callId, out CallEntry call)
    {
        if (_calls.TryGetValue(callId, out var found) && !found.IsTerminal)
        {
            call = found;
            return true;
        }

        Reject(message, PhoneFailureReason.NotFound, $"No active call {callId}.");
        call = null!;
        return false;
    }

    private static bool HasProviderId(CallEntry call) => call.ProviderCallId is not null;

    // ---------------------------------------------------------------------
    // Registration
    // ---------------------------------------------------------------------

    private void HandleRegister(RegisterCommand command, SubmitCommandMessage message)
    {
        var request = command.Request;

        var options = new ProviderRegistrationOptions
        {
            UserName = request.UserName,
            Domain = request.Domain,
            Password = request.Password,
            DisplayName = request.DisplayName,
            AuthorizationName = request.AuthorizationName,
            ServerAddress = request.Server?.AbsoluteUri,
            IsCurrent = request.IsCurrent,
        };

        _metrics.RegistrationAttempted();
        SetRegistration(request.AccountId, RegistrationState.Registering, $"{request.UserName}@{request.Domain}");

        var accountId = request.AccountId;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await _provider.RegisterAsync(accountId, options, _shutdown.Token).ConfigureAwait(false);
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

        Accept(message);
    }

    private void HandleUnregister(UnregisterCommand command, SubmitCommandMessage message)
    {
        if (!_registrations.ContainsKey(command.AccountId))
        {
            Reject(message, PhoneFailureReason.NotFound, $"Account {command.AccountId} is not registered.");
            return;
        }

        var accountId = command.AccountId;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await _provider.UnregisterAsync(accountId, _shutdown.Token).ConfigureAwait(false);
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

        Accept(message);
    }

    private void SetRegistration(
        AccountId accountId,
        RegistrationState state,
        string? identity = null,
        int? retryAttempt = null,
        DateTimeOffset? nextRetryAt = null,
        PhoneFailure? failure = null)
    {
        var existing = _registrations.GetValueOrDefault(accountId);

        var snapshot = new RegistrationSnapshot(
            accountId,
            state,
            identity ?? existing?.Identity ?? accountId.Value,
            _time.GetUtcNow(),
            retryAttempt,
            nextRetryAt,
            failure);

        _registrations[accountId] = snapshot;
        Emit(new RegistrationChangedEvent(snapshot));
    }

    // ---------------------------------------------------------------------
    // Outbound calls
    // ---------------------------------------------------------------------

    private void HandleMakeCall(MakeCallCommand command, SubmitCommandMessage message)
    {
        if (string.IsNullOrWhiteSpace(command.Request.Destination))
        {
            Reject(message, PhoneFailureReason.InvalidDestination, "A destination is required.");
            return;
        }

        var call = new CallEntry
        {
            Id = CallId.New(),
            Token = CallToken.New(),
            AccountId = command.Request.AccountId,
            Direction = CallDirection.Outgoing,
            StartedAt = _time.GetUtcNow(),
            RemoteParty = new RemoteParty(command.Request.Destination, null, null),
        };

        if (!_lines.TryClaim(call.Id, IsCallTerminal, out var lineNumber, out var evicted))
        {
            Reject(message, PhoneFailureReason.Busy, "Both lines are occupied.");
            return;
        }

        RemoveEvicted(evicted);

        call.LineNumber = lineNumber;
        call.State = CallState.OutgoingDialing;
        _calls[call.Id] = call;
        _byToken[call.Token] = call.Id;
        _metrics.CallStarted(CallDirection.Outgoing);

        Emit(new CallAddedEvent(call.ToSnapshot()), command.Id);
        EmitLinesChanged(command.Id);

        if (ActiveCallToHold(call) is { } active)
        {
            // As when answering: the active call is held, and confirmed held, before the second one
            // exists. Both calls share one microphone, so dialling first would let the active
            // caller hear the second conversation.
            StartHold(
                active,
                command.Id,
                onConfirmed: () => DialNow(call, command),
                onFailed: failure =>
                {
                    CoreLog.AutoHoldFailed(_logger, active.Id);
                    EmitNotice(
                        PhoneNoticeSeverity.Warning,
                        "The active call could not be held, so the new call was not placed.",
                        failure);
                    FailCall(call, failure);
                });
        }
        else
        {
            DialNow(call, command);
        }

        Accept(message, call.Id);
    }

    private void DialNow(CallEntry call, MakeCallCommand command)
    {
        if (call.IsTerminal)
        {
            // Hung up while the other call was being held. The held call stays held until the user
            // decides otherwise.
            return;
        }

        // CallOperation.None: the call's own state already says it is dialling, so reporting a
        // pending operation as well would say the same thing twice. The deadline still applies.
        var operation = BeginOperation(
            call,
            CallOperation.None,
            command.Id,
            _options.Deadlines.Dial,
            onFailed: failure => FailCall(call, failure),
            onAccepted: result =>
            {
                if (result is ProviderOperationResult<ProviderCallId> named && named.Value is { } providerCallId)
                {
                    BindProviderCallId(call, providerCallId);
                }
            });

        var destination = command.Request.Destination;
        var accountId = command.Request.AccountId;
        var token = call.Token;

        DispatchToProvider(
            operation.Id,
            CallOperation.None,
            async ct => await _provider.MakeCallAsync(accountId, destination, token, ct).ConfigureAwait(false));
    }

    /// <summary>The call that must be held before another one may use the microphone, if any.</summary>
    private CallEntry? ActiveCallToHold(CallEntry next) =>
        _options.Lines.AutoHoldWhenAnsweringSecondCall &&
        AudioOwner() is { State: CallState.Connected } active &&
        active.Id != next.Id &&
        !active.HoldState.HasFlag(HoldState.LocalHeld) &&
        HasProviderId(active)
            ? active
            : null;

    private void BindProviderCallId(CallEntry call, ProviderCallId providerCallId)
    {
        call.ProviderCallId = providerCallId;
        _byProviderCallId[providerCallId.Value] = call.Id;
    }

    // ---------------------------------------------------------------------
    // Answering, with the second-call hold sequence
    // ---------------------------------------------------------------------

    private void HandleAnswer(AnswerCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (!CallStateMachine.IsAlerting(call.State))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} is not ringing.");
            return;
        }

        if (!HasProviderId(call))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} has no provider identity yet.");
            return;
        }

        if (ActiveCallToHold(call) is { } active)
        {
            // The active call is held and confirmed before the ringing call is
            // answered. If the hold fails we do not answer: bridging a customer to a second caller
            // is worse than missing the second call.
            StartHold(
                active,
                command.Id,
                onConfirmed: () => AnswerNow(call, command.Id),
                onFailed: failure =>
                {
                    CoreLog.AutoHoldFailed(_logger, active.Id);
                    EmitNotice(
                        PhoneNoticeSeverity.Warning,
                        "The active call could not be held, so the incoming call was not answered.",
                        failure);
                });
        }
        else
        {
            AnswerNow(call, command.Id);
        }

        Accept(message);
    }

    private void AnswerNow(CallEntry call, CommandId commandId)
    {
        if (call.IsTerminal || !CallStateMachine.IsAlerting(call.State) || call.ProviderCallId is not { } providerCallId)
        {
            // The caller gave up while we were holding the other line. Nothing to do, and the
            // held call stays held until the user decides otherwise.
            return;
        }

        var operation = BeginOperation(
            call,
            CallOperation.Answering,
            commandId,
            _options.Deadlines.Answer,
            onFailed: failure => EmitNotice(PhoneNoticeSeverity.Warning, "The call could not be answered.", failure));

        EmitCallChanged(call, commandId);

        DispatchToProvider(
            operation.Id,
            CallOperation.Answering,
            ct => _provider.AnswerAsync(providerCallId, ct));
    }

    // ---------------------------------------------------------------------
    // Hold, resume and switching
    // ---------------------------------------------------------------------

    private PendingOperation StartHold(
        CallEntry call,
        CommandId commandId,
        Action? onConfirmed = null,
        Action<PhoneFailure>? onFailed = null)
    {
        if (FindOperation(call.Id, CallOperation.Holding) is { } underWay)
        {
            // Asking again would be refused, or would replace whatever waits for the first answer.
            underWay.OnConfirmed += onConfirmed;
            underWay.OnFailed += onFailed;
            return underWay;
        }

        var operation = BeginOperation(
            call,
            CallOperation.Holding,
            commandId,
            _options.Deadlines.Hold,
            onConfirmed,
            onFailed);

        EmitCallChanged(call, commandId);

        var providerCallId = call.ProviderCallId!.Value;
        DispatchToProvider(operation.Id, CallOperation.Holding, ct => _provider.HoldAsync(providerCallId, ct));

        return operation;
    }

    private PendingOperation StartResume(
        CallEntry call,
        CommandId commandId,
        Action? onConfirmed = null,
        Action<PhoneFailure>? onFailed = null)
    {
        var operation = BeginOperation(
            call,
            CallOperation.Resuming,
            commandId,
            _options.Deadlines.Resume,
            onConfirmed,
            onFailed);

        EmitCallChanged(call, commandId);

        var providerCallId = call.ProviderCallId!.Value;
        DispatchToProvider(operation.Id, CallOperation.Resuming, ct => _provider.ResumeAsync(providerCallId, ct));

        return operation;
    }

    private void HandleHold(HoldCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (call.State != CallState.Connected)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} is not connected.");
            return;
        }

        if (call.HoldState.HasFlag(HoldState.LocalHeld))
        {
            Accept(message);
            return;
        }

        if (!HasProviderId(call))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} has no provider identity yet.");
            return;
        }

        StartHold(call, command.Id);
        Accept(message);
    }

    private void HandleResume(ResumeCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (!call.HoldState.HasFlag(HoldState.LocalHeld))
        {
            Accept(message);
            return;
        }

        if (!HasProviderId(call))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} has no provider identity yet.");
            return;
        }

        StartResume(call, command.Id);
        Accept(message);
    }

    private void HandleSwitchTo(SwitchToCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var target))
        {
            return;
        }

        if (target.OwnsLocalAudio && target.HoldState == HoldState.None)
        {
            Accept(message);
            return;
        }

        if (!HasProviderId(target))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {target.Id} has no provider identity yet.");
            return;
        }

        var current = AudioOwner();
        var mustHoldFirst =
            _options.Lines.AutoHoldWhenSwitchingCalls &&
            current is not null &&
            current.Id != target.Id &&
            current.State == CallState.Connected &&
            !current.HoldState.HasFlag(HoldState.LocalHeld) &&
            HasProviderId(current);

        if (mustHoldFirst)
        {
            StartHold(
                current!,
                command.Id,
                onConfirmed: () => ResumeForSwitch(target, current!, command.Id),
                onFailed: failure => EmitNotice(
                    PhoneNoticeSeverity.Warning,
                    "The active call could not be held, so the line was not switched.",
                    failure));
        }
        else
        {
            ResumeForSwitch(target, previous: null, command.Id);
        }

        Accept(message);
    }

    /// <summary>
    /// Second half of a line switch: bring the target back and move audio to it.
    /// </summary>
    /// <remarks>
    /// There must be an attempt to restore the previous call when the resume fails,
    /// and a result describing both outcomes — otherwise a failed switch leaves the agent holding
    /// two silent lines with no explanation.
    /// </remarks>
    private void ResumeForSwitch(CallEntry target, CallEntry? previous, CommandId commandId)
    {
        if (target.IsTerminal)
        {
            RestorePrevious(previous, commandId, "The call switched to had already ended.");
            return;
        }

        if (!target.HoldState.HasFlag(HoldState.LocalHeld))
        {
            SetAudioOwner(target);
            return;
        }

        StartResume(
            target,
            commandId,
            onConfirmed: () => SetAudioOwner(target),
            onFailed: failure =>
            {
                RestorePrevious(previous, commandId, "The call could not be resumed.", failure);
            });
    }

    private void RestorePrevious(
        CallEntry? previous,
        CommandId commandId,
        string what,
        PhoneFailure? failure = null)
    {
        if (previous is null || previous.IsTerminal || !HasProviderId(previous))
        {
            EmitNotice(PhoneNoticeSeverity.Warning, what, failure);
            return;
        }

        StartResume(
            previous,
            commandId,
            onConfirmed: () =>
            {
                SetAudioOwner(previous);
                EmitNotice(
                    PhoneNoticeSeverity.Warning,
                    $"{what} The previous call was restored.",
                    failure);
            },
            onFailed: recoveryFailure => EmitNotice(
                PhoneNoticeSeverity.Error,
                $"{what} The previous call could not be restored either.",
                recoveryFailure));
    }

    // ---------------------------------------------------------------------
    // Ending calls
    // ---------------------------------------------------------------------

    private void HandleHangUp(HangUpCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (call.ProviderCallId is not { } providerCallId)
        {
            // Dialled but never named by the provider. Nothing to hang up remotely; end it here.
            EndCall(call, CallDisposition.Cancelled, failure: null);
            Accept(message);
            return;
        }

        StartHangUp(call, providerCallId, command.Id);
        Accept(message);
    }

    private void StartHangUp(CallEntry call, ProviderCallId providerCallId, CommandId commandId)
    {
        var operation = BeginOperation(
            call,
            CallOperation.Disconnecting,
            commandId,
            _options.Deadlines.HangUp,
            onFailed: _ => EndCall(call, CallDisposition.LocalHangUp, failure: null));

        if (CallStateMachine.CanTransition(call.State, CallState.Disconnecting))
        {
            call.State = CallState.Disconnecting;
        }

        call.Disposition = CallDisposition.LocalHangUp;
        EmitCallChanged(call, commandId);

        DispatchToProvider(operation.Id, CallOperation.Disconnecting, ct => _provider.HangUpAsync(providerCallId, ct));
    }

    private void HandleReject(RejectCallCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (!CallStateMachine.IsAlerting(call.State))
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} is not ringing.");
            return;
        }

        if (call.ProviderCallId is not { } providerCallId)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} has no provider identity yet.");
            return;
        }

        var operation = BeginOperation(
            call,
            CallOperation.Disconnecting,
            command.Id,
            _options.Deadlines.HangUp,
            onFailed: _ => EndCall(call, CallDisposition.Rejected, failure: null));

        call.Disposition = CallDisposition.Rejected;
        EmitCallChanged(call, command.Id);

        DispatchToProvider(
            operation.Id,
            CallOperation.Disconnecting,
            ct => _provider.RejectAsync(providerCallId, RejectReason.Decline, ct));

        Accept(message);
    }

    // ---------------------------------------------------------------------
    // Media
    // ---------------------------------------------------------------------

    private void HandleSetMute(SetMuteCommand command, SubmitCommandMessage message)
    {
        if (_isMuted == command.Muted)
        {
            Accept(message);
            return;
        }

        _isMuted = command.Muted;
        Emit(new MuteChangedEvent(_isMuted), command.Id);

        // Mute is a property of the phone, but every provider surveyed applies it per call, so it
        // lands on whichever call holds the microphone now — and SetAudioOwner applies it again to
        // whichever holds it next.
        if (AudioOwner() is { } owner)
        {
            ApplyMuteTo(owner);
        }

        Accept(message);
    }

    /// <summary>
    /// Switches do-not-disturb on or off.
    /// </summary>
    /// <remarks>
    /// The count restarts at zero on every change, in both directions: leaving do-not-disturb
    /// clears it, and entering it begins a fresh session. Only the count is cleared — the refused
    /// calls were each reported as ordinary events, so a consumer keeping history loses nothing.
    /// </remarks>
    private void HandleSetDoNotDisturb(SetDoNotDisturbCommand command, SubmitCommandMessage message)
    {
        if (_doNotDisturb == command.Enabled)
        {
            Accept(message);
            return;
        }

        _doNotDisturb = command.Enabled;
        _missedWhileDoNotDisturb = 0;

        Emit(new DoNotDisturbChangedEvent(_doNotDisturb, _missedWhileDoNotDisturb), command.Id);
        Accept(message);
    }

    private void HandleSendDtmf(SendDtmfCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (call.State != CallState.Connected)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} is not connected.");
            return;
        }

        if (call.ProviderCallId is not { } providerCallId)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {call.Id} has no provider identity yet.");
            return;
        }

        // Checked here as well as at the wire boundary, because the coordinator is usable directly
        // and a nonsensical duration reaching a native stack is not something to discover there.
        if (!DtmfTone.IsValid(command.Duration))
        {
            Reject(
                message,
                PhoneFailureReason.Unsupported,
                $"A DTMF tone must last between {DtmfTone.MinimumDuration.TotalMilliseconds:F0}ms and " +
                $"{DtmfTone.MaximumDuration.TotalSeconds:F0}s.");
            return;
        }

        var request = new DtmfRequest(command.Digit, command.Duration);

        _tones = InOrder(
            _tones,
            async () =>
            {
                try
                {
                    await _provider.SendDtmfAsync(providerCallId, request, _shutdown.Token).ConfigureAwait(false);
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

        Accept(message);
    }

    private void HandleSelectAudioDevices(SelectAudioDevicesCommand command, SubmitCommandMessage message)
    {
        if (_audioDevices is null)
        {
            Reject(message, PhoneFailureReason.Unsupported, "This provider does not manage audio devices.");
            return;
        }

        var devices = _audioDevices;
        var selection = command.Selection;

        // The ringer is the agent's, not the provider's. An app plays the ringtone itself on the
        // device named here (D-6), so this is accepted whatever the stack underneath can do —
        // two of the three surveyed providers have no distinct ring output at all, and refusing
        // would take "ring the speakers while the headset is on my head" away from exactly the
        // deployments that need it most.
        if (selection.RingDeviceId is not null)
        {
            _ringDeviceId = selection.RingDeviceId;
            RepublishAudioRoute();
        }

        // Forwarded only where it means something. A provider that cannot route ring audio should
        // not be asked to, and one that can may still want to.
        if (selection.RingDeviceId is not null &&
            !_provider.Capabilities.Supports(PhoneFeatures.RingDeviceSelection))
        {
            selection = selection with { RingDeviceId = null };

            if (selection.InputDeviceId is null && selection.OutputDeviceId is null)
            {
                // Nothing left for the provider to do.
                Accept(message);
                return;
            }
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await devices.SelectDevicesAsync(selection, _shutdown.Token).ConfigureAwait(false);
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

        Accept(message);
    }
}
