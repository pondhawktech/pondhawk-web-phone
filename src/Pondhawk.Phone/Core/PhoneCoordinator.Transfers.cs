// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// Transfer workflows. Everything here runs on the coordinator's loop.
/// </summary>
/// <remarks>
/// The rule that shapes all of it: there is a customer on the original call, and nothing may
/// silently drop them. A transfer that fails must leave the agent talking to someone, or must say
/// clearly that it could not.
/// </remarks>
internal sealed partial class PhoneCoordinator
{
    private readonly Dictionary<CallId, BlindTransferSnapshot> _blindTransfers = [];
    private readonly Dictionary<TransferId, AttendedTransfer> _attended = [];

    // ---------------------------------------------------------------------
    // Blind transfer
    // ---------------------------------------------------------------------

    private void HandleBlindTransfer(BlindTransferCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(command.Destination))
        {
            Reject(message, PhoneFailureReason.InvalidDestination, "A destination is required.");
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

        if (!_provider.Capabilities.Supports(PhoneFeatures.BlindTransfer))
        {
            Reject(message, PhoneFailureReason.Unsupported, "This provider cannot transfer calls.");
            return;
        }

        _metrics.BlindTransferAttempted();

        SetBlindTransfer(new BlindTransferSnapshot(
            call.Id, command.Destination, BlindTransferState.Requested, null), command.Id);

        var operation = BeginOperation(
            call,
            CallOperation.Transferring,
            command.Id,
            _options.Deadlines.Transfer,
            onFailed: failure => FailBlindTransfer(call.Id, failure, BlindTransferState.Failed),
            onAccepted: _ => SetBlindTransfer(
                _blindTransfers[call.Id] with { State = BlindTransferState.ProviderPending }));

        EmitCallChanged(call, command.Id);

        var destination = command.Destination;
        DispatchToProvider(
            operation.Id,
            CallOperation.Transferring,
            ct => _provider.BlindTransferAsync(providerCallId, destination, ct));

        Accept(message);
    }

    private void SetBlindTransfer(BlindTransferSnapshot transfer, CommandId? causedBy = null)
    {
        _blindTransfers[transfer.CallId] = transfer;

        if (transfer.State is BlindTransferState.Succeeded or BlindTransferState.Failed
            or BlindTransferState.TimedOut)
        {
            _metrics.BlindTransferSettled(transfer.State);
        }

        Emit(new BlindTransferChangedEvent(transfer), causedBy);
    }

    private void FailBlindTransfer(CallId callId, PhoneFailure failure, BlindTransferState state)
    {
        if (!_blindTransfers.TryGetValue(callId, out var transfer))
        {
            return;
        }

        SetBlindTransfer(transfer with { State = state, Failure = failure });

        // The call itself is untouched. A refused transfer leaves the agent still talking to the
        // customer, which is the only acceptable outcome.
        EmitNotice(
            PhoneNoticeSeverity.Warning,
            $"The call could not be transferred to {transfer.Destination}.",
            failure);
    }

    // ---------------------------------------------------------------------
    // Attended transfer
    // ---------------------------------------------------------------------

    /// <summary>The coordinator's working state for one attended transfer.</summary>
    private sealed class AttendedTransfer
    {
        public required TransferId Id { get; init; }

        public required CallId OriginalCallId { get; init; }

        public required string Destination { get; init; }

        public required AccountId AccountId { get; init; }

        public CallId? ConsultationCallId { get; set; }

        public AttendedTransferState State { get; set; } = AttendedTransferState.Created;

        public PhoneFailure? Failure { get; set; }

        public bool IsFinished =>
            State is AttendedTransferState.Completed
                or AttendedTransferState.Cancelled
                or AttendedTransferState.Failed;

        public AttendedTransferSnapshot ToSnapshot() =>
            new(Id, OriginalCallId, ConsultationCallId, Destination, State, Failure);
    }

    private void HandleBeginAttendedTransfer(BeginAttendedTransferCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var original))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(command.Destination))
        {
            Reject(message, PhoneFailureReason.InvalidDestination, "A destination is required.");
            return;
        }

        if (!_provider.Capabilities.Supports(PhoneFeatures.AttendedTransfer))
        {
            Reject(message, PhoneFailureReason.Unsupported, "This provider cannot transfer calls.");
            return;
        }

        // The original call must be established and hold a line.
        if (original.State != CallState.Connected || original.LineNumber is null)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {original.Id} is not on a connected line.");
            return;
        }

        if (original.ProviderCallId is null)
        {
            Reject(message, PhoneFailureReason.InvalidState, $"Call {original.Id} has no provider identity yet.");
            return;
        }

        if (_attended.Values.Any(transfer => !transfer.IsFinished))
        {
            Reject(message, PhoneFailureReason.InvalidState, "A transfer is already in progress.");
            return;
        }

        // Step 2: the consultation needs the other appearance. With two lines, a transfer occupies
        // both, so there has to be one free.
        if (!_lines.HasFreeLine() && !_calls.Values.Any(call => call.IsTerminal && call.LineNumber is not null))
        {
            Reject(message, PhoneFailureReason.Busy, "The other line is occupied, so there is nowhere to consult.");
            return;
        }

        var transfer = new AttendedTransfer
        {
            Id = TransferId.New(),
            OriginalCallId = original.Id,
            Destination = command.Destination,
            AccountId = original.AccountId,
        };

        _attended[transfer.Id] = transfer;
        _metrics.AttendedTransferAttempted();
        SetAttendedState(transfer, AttendedTransferState.Created, command.Id);

        if (original.HoldState.HasFlag(HoldState.LocalHeld))
        {
            DialConsultation(transfer, command.Id);
        }
        else
        {
            // Steps 3 and 4: hold the original and wait for confirmation before dialling. Dialling
            // first would put the customer on an open microphone next to a colleague.
            SetAttendedState(transfer, AttendedTransferState.HoldingOriginal, command.Id);

            StartHold(
                original,
                command.Id,
                onConfirmed: () => DialConsultation(transfer, command.Id),
                onFailed: failure => FailAttended(
                    transfer, failure, "The call could not be held, so the transfer did not start."));
        }

        Accept(message, transfer.Id);
    }

    /// <summary>Steps 5 and 6: place the consultation call on the free line.</summary>
    private void DialConsultation(AttendedTransfer transfer, CommandId commandId)
    {
        if (transfer.IsFinished || !_calls.TryGetValue(transfer.OriginalCallId, out var original) || original.IsTerminal)
        {
            // The customer hung up while we were holding them. There is nobody left to transfer,
            // so the consultation must not be placed at all.
            AbandonAttended(transfer, "The caller hung up before the transfer could start.");
            return;
        }

        var consultation = new CallEntry
        {
            Id = CallId.New(),
            Token = CallToken.New(),
            AccountId = transfer.AccountId,
            Direction = CallDirection.Outgoing,
            StartedAt = _time.GetUtcNow(),
            RemoteParty = new RemoteParty(transfer.Destination, null, null),
        };

        if (!_lines.TryClaim(consultation.Id, IsCallTerminal, out var lineNumber, out var evicted))
        {
            FailAttended(
                transfer,
                PhoneFailure.Create(PhoneFailureReason.Busy, "No line was free for the consultation."),
                "There was nowhere to place the consultation call.");

            return;
        }

        RemoveEvicted(evicted);

        consultation.LineNumber = lineNumber;
        consultation.State = CallState.OutgoingDialing;
        _calls[consultation.Id] = consultation;
        _byToken[consultation.Token] = consultation.Id;

        transfer.ConsultationCallId = consultation.Id;

        Emit(new CallAddedEvent(consultation.ToSnapshot()), commandId);
        EmitLinesChanged(commandId);
        SetAttendedState(transfer, AttendedTransferState.DialingConsultation, commandId);

        var operation = BeginOperation(
            consultation,
            CallOperation.None,
            commandId,
            _options.Deadlines.Dial,
            onFailed: failure => FailCall(consultation, failure),
            onAccepted: result =>
            {
                if (result is ProviderOperationResult<ProviderCallId> named && named.Value is { } providerCallId)
                {
                    BindProviderCallId(consultation, providerCallId);
                }
            });

        var destination = transfer.Destination;
        var accountId = transfer.AccountId;
        var token = consultation.Token;

        DispatchToProvider(
            operation.Id,
            CallOperation.None,
            async ct => await _provider.MakeCallAsync(accountId, destination, token, ct).ConfigureAwait(false));
    }

    private void HandleCompleteAttendedTransfer(
        CompleteAttendedTransferCommand command,
        SubmitCommandMessage message)
    {
        if (!_attended.TryGetValue(command.TransferId, out var transfer) || transfer.IsFinished)
        {
            Reject(message, PhoneFailureReason.NotFound, $"No transfer {command.TransferId} in progress.");
            return;
        }

        // Completing before the destination has answered would hand the
        // customer to a ringing phone.
        if (transfer.ConsultationCallId is not { } consultationId ||
            !_calls.TryGetValue(consultationId, out var consultation) ||
            consultation.State != CallState.Connected)
        {
            Reject(message, PhoneFailureReason.InvalidState, "The consultation call is not connected yet.");
            return;
        }

        if (!_calls.TryGetValue(transfer.OriginalCallId, out var original) || original.IsTerminal)
        {
            Reject(message, PhoneFailureReason.NotFound, "The original caller is no longer on the line.");
            return;
        }

        if (original.ProviderCallId is not { } originalProviderId ||
            consultation.ProviderCallId is not { } consultationProviderId)
        {
            Reject(message, PhoneFailureReason.InvalidState, "A call has no provider identity yet.");
            return;
        }

        SetAttendedState(transfer, AttendedTransferState.Completing, command.Id);

        var operation = BeginOperation(
            original,
            CallOperation.Transferring,
            command.Id,
            _options.Deadlines.Transfer,
            onFailed: failure => CompletionFailed(transfer, failure));

        EmitCallChanged(original, command.Id);

        var destination = transfer.Destination;
        DispatchToProvider(
            operation.Id,
            CallOperation.Transferring,
            ct => _provider.AttendedTransferAsync(
                originalProviderId, consultationProviderId, destination, ct));

        Accept(message);
    }

    /// <summary>
    /// A failed completion never destroys the original caller.
    /// </summary>
    private void CompletionFailed(AttendedTransfer transfer, PhoneFailure failure)
    {
        if (transfer.IsFinished)
        {
            return;
        }

        // Back to consulting. Both calls are still up, so the agent can retry, cancel, or simply
        // talk to the customer again — the one thing that must not happen is losing them.
        transfer.Failure = failure;
        SetAttendedState(transfer, AttendedTransferState.ConsultationConnected);

        EmitNotice(
            PhoneNoticeSeverity.Warning,
            "The transfer could not be completed. Both calls are still connected; retry or cancel.",
            failure);
    }

    private void HandleCancelAttendedTransfer(CancelAttendedTransferCommand command, SubmitCommandMessage message)
    {
        if (!_attended.TryGetValue(command.TransferId, out var transfer) || transfer.IsFinished)
        {
            Reject(message, PhoneFailureReason.NotFound, $"No transfer {command.TransferId} in progress.");
            return;
        }

        CancelAttended(transfer, command.Id);
        Accept(message);
    }

    /// <summary>End the consultation, then bring the customer back.</summary>
    private void CancelAttended(AttendedTransfer transfer, CommandId commandId)
    {
        SetAttendedState(transfer, AttendedTransferState.Cancelling, commandId);

        if (transfer.ConsultationCallId is { } consultationId &&
            _calls.TryGetValue(consultationId, out var consultation) &&
            !consultation.IsTerminal)
        {
            if (consultation.ProviderCallId is { } providerCallId)
            {
                var operation = BeginOperation(
                    consultation,
                    CallOperation.Disconnecting,
                    commandId,
                    _options.Deadlines.HangUp,
                    // Tolerated, not required: whether the consultation ends cleanly has no bearing
                    // on the customer we still have to recover.
                    onFailed: _ => RecoverOriginal(transfer, commandId));

                consultation.Disposition = CallDisposition.LocalHangUp;
                EmitCallChanged(consultation, commandId);

                DispatchToProvider(
                    operation.Id,
                    CallOperation.Disconnecting,
                    ct => _provider.HangUpAsync(providerCallId, ct));
            }
            else
            {
                EndCall(consultation, CallDisposition.Cancelled, failure: null);
            }
        }

        RecoverOriginal(transfer, commandId);
    }

    /// <summary>
    /// The workflow is not cancelled until the customer is back.
    /// </summary>
    private void RecoverOriginal(AttendedTransfer transfer, CommandId commandId)
    {
        if (transfer.IsFinished || transfer.State == AttendedTransferState.RecoveringOriginal)
        {
            return;
        }

        if (!_calls.TryGetValue(transfer.OriginalCallId, out var original) || original.IsTerminal)
        {
            // Nothing to recover: the customer had already gone. Not a failure of recovery.
            SetAttendedState(transfer, AttendedTransferState.Cancelled);
            return;
        }

        SetAttendedState(transfer, AttendedTransferState.RecoveringOriginal);

        if (!original.HoldState.HasFlag(HoldState.LocalHeld))
        {
            SetAudioOwner(original);
            SetAttendedState(transfer, AttendedTransferState.Cancelled);
            return;
        }

        StartResume(
            original,
            commandId,
            onConfirmed: () =>
            {
                SetAudioOwner(original);
                SetAttendedState(transfer, AttendedTransferState.Cancelled);
            },
            onFailed: failure =>
            {
                // A distinct reason on purpose: the customer is still on the line and the agent
                // cannot hear them. That is not a generic failure, and the app must say so.
                transfer.Failure = PhoneFailure.Create(
                    PhoneFailureReason.OriginalCallRecoveryFailed,
                    "The transfer was cancelled but the original call could not be resumed.");

                SetAttendedState(transfer, AttendedTransferState.Failed);

                EmitNotice(
                    PhoneNoticeSeverity.Error,
                    "The original caller could not be brought back. They are still connected but cannot be heard.",
                    transfer.Failure);
            });
    }

    private void FailAttended(AttendedTransfer transfer, PhoneFailure failure, string message)
    {
        if (transfer.IsFinished)
        {
            return;
        }

        transfer.Failure = failure;
        SetAttendedState(transfer, AttendedTransferState.Failed);
        EmitNotice(PhoneNoticeSeverity.Warning, message, failure);
    }

    /// <summary>The transfer became pointless because the customer went away.</summary>
    private void AbandonAttended(AttendedTransfer transfer, string message)
    {
        if (transfer.IsFinished)
        {
            return;
        }

        SetAttendedState(transfer, AttendedTransferState.Cancelled);
        EmitNotice(PhoneNoticeSeverity.Information, message);
    }

    private void SetAttendedState(AttendedTransfer transfer, AttendedTransferState state, CommandId? causedBy = null)
    {
        transfer.State = state;

        if (transfer.IsFinished)
        {
            _metrics.AttendedTransferSettled(state);
        }

        Emit(new AttendedTransferChangedEvent(transfer.ToSnapshot()), causedBy);
    }

    // ---------------------------------------------------------------------
    // Reacting to what happens to the calls underneath a transfer
    // ---------------------------------------------------------------------

    private void HandleTransferProgress(TransferProgressEvent progress)
    {
        var call = Resolve(progress);
        if (call is null)
        {
            return;
        }

        if (_blindTransfers.TryGetValue(call.Id, out var blind) &&
            blind.State is not (BlindTransferState.Succeeded or BlindTransferState.Failed))
        {
            switch (progress.Progress)
            {
                case TransferProgress.Ringing:
                    SetBlindTransfer(blind with { State = BlindTransferState.Ringing });
                    break;

                case TransferProgress.Succeeded:
                    ResolveConfirmed(call.Id, CallOperation.Transferring);
                    SetBlindTransfer(blind with { State = BlindTransferState.Succeeded });
                    break;

                case TransferProgress.Failed:
                    ResolveConfirmed(call.Id, CallOperation.Transferring);
                    FailBlindTransfer(
                        call.Id,
                        progress.Failure ?? PhoneFailure.Create(
                            PhoneFailureReason.RemoteRejected, "The transfer was refused."),
                        BlindTransferState.Failed);
                    break;

                default:
                    break;
            }

            return;
        }

        var attended = _attended.Values.FirstOrDefault(
            transfer => !transfer.IsFinished && transfer.OriginalCallId == call.Id);

        if (attended is null)
        {
            return;
        }

        switch (progress.Progress)
        {
            case TransferProgress.Succeeded:
                ResolveConfirmed(call.Id, CallOperation.Transferring);
                SetAttendedState(attended, AttendedTransferState.Completed);
                break;

            case TransferProgress.Failed:
                ResolveConfirmed(call.Id, CallOperation.Transferring);
                CompletionFailed(
                    attended,
                    progress.Failure ?? PhoneFailure.Create(
                        PhoneFailureReason.RemoteRejected, "The transfer was refused."));
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Moves an attended transfer along as its consultation call rings and is answered.
    /// </summary>
    /// <remarks>
    /// Ringing is optional: a destination may answer without ever being reported as alerting.
    /// </remarks>
    private void NoteCallProgressForTransfers(CallEntry call)
    {
        var transfer = _attended.Values.FirstOrDefault(candidate => candidate.ConsultationCallId == call.Id);

        if (transfer?.State is not (AttendedTransferState.DialingConsultation
            or AttendedTransferState.ConsultationRinging))
        {
            return;
        }

        AttendedTransferState? next = call.State switch
        {
            CallState.OutgoingRinging or CallState.EarlyMedia => AttendedTransferState.ConsultationRinging,
            CallState.Connected => AttendedTransferState.ConsultationConnected,
            _ => null,
        };

        if (next is { } state && state != transfer.State)
        {
            SetAttendedState(transfer, state);
        }
    }

    /// <summary>
    /// Keeps a transfer honest when a call underneath it ends on its own.
    /// </summary>
    /// <remarks>
    /// The transfer races are mostly handled here. A caller hanging up mid-consultation, a destination
    /// giving up, both ending at once — each has to leave the workflow in a state that describes
    /// what actually happened rather than what was hoped for.
    /// </remarks>
    private void NoteCallEndedForTransfers(CallEntry call)
    {
        if (_blindTransfers.TryGetValue(call.Id, out var blind) &&
            blind.State is BlindTransferState.Requested or BlindTransferState.ProviderPending
                or BlindTransferState.Ringing)
        {
            SetBlindTransfer(blind with
            {
                State = call.Disposition == CallDisposition.BlindTransferred
                    ? BlindTransferState.Succeeded
                    : BlindTransferState.Failed,
            });
        }

        foreach (var transfer in _attended.Values.Where(candidate => !candidate.IsFinished).ToArray())
        {
            if (transfer.OriginalCallId == call.Id)
            {
                if (call.Disposition == CallDisposition.AttendedTransferred)
                {
                    SetAttendedState(transfer, AttendedTransferState.Completed);
                    continue;
                }

                // The customer hung up. Whatever stage this had reached, there is nothing left to
                // transfer, and the consultation call is now the agent's own business.
                AbandonAttended(transfer, "The caller hung up, so the transfer was abandoned.");
                continue;
            }

            if (transfer.ConsultationCallId != call.Id)
            {
                continue;
            }

            if (call.Disposition == CallDisposition.AttendedTransferred)
            {
                continue;
            }

            // The destination gave up or refused. The customer is still held and must come back.
            EmitNotice(
                PhoneNoticeSeverity.Information,
                "The consultation call ended, so the original caller is being brought back.");

            RecoverOriginal(transfer, CommandId.New());
        }
    }

    /// <summary>
    /// Drops settled transfers once the call they describe has left the display.
    /// </summary>
    /// <remarks>
    /// A transfer is worth showing while it is happening and for as long as its call is presented.
    /// After that it is history, and history belongs to the consumer (D-4) — it has already
    /// been reported as events.
    /// </remarks>
    private void ForgetSettledTransfers(CallId callId)
    {
        _blindTransfers.Remove(callId);

        foreach (var transfer in _attended.Values.ToArray())
        {
            if (!transfer.IsFinished)
            {
                continue;
            }

            var describesLiveCall =
                _calls.ContainsKey(transfer.OriginalCallId) ||
                (transfer.ConsultationCallId is { } consultation && _calls.ContainsKey(consultation));

            if (!describesLiveCall)
            {
                _attended.Remove(transfer.Id);
            }
        }
    }

    private IReadOnlyList<AttendedTransferSnapshot> AttendedSnapshots() =>
        [.. _attended.Values.Select(transfer => transfer.ToSnapshot())];

    private IReadOnlyList<BlindTransferSnapshot> BlindSnapshots() => [.. _blindTransfers.Values];
}
