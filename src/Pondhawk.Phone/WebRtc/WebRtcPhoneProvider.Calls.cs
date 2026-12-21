// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.WebRtc;

/// <summary>What happens to calls, and the transfers they take part in.</summary>
internal sealed partial class WebRtcPhoneProvider
{
    private sealed class Call(string id, CallDirection direction)
    {
        public ProviderCallId Id { get; } = new(id);

        public CallDirection Direction { get; } = direction;

        public CallToken? Token { get; init; }

        public bool Connected { get; set; }

        public HoldState Hold { get; set; }

        public Transfer? Transfer { get; set; }
    }

    /// <summary>A transfer in progress.</summary>
    /// <remarks>
    /// The PBX ends our calls once it has joined the others together, and it may do so before it
    /// answers the request to transfer. A call that ends in that window is kept in
    /// <see cref="Ended"/> until the answer says whether it was transferred or merely hung up.
    /// </remarks>
    private sealed class Transfer(Call original, Call? consultation)
    {
        public Call Original { get; } = original;

        public Call? Consultation { get; } = consultation;

        public bool Accepted { get; set; }

        public List<(Call Call, EngineEvent Event)> Ended { get; } = [];

        public CallDisposition Disposition =>
            Consultation is null ? CallDisposition.BlindTransferred : CallDisposition.AttendedTransferred;

        public IEnumerable<Call> Calls => Consultation is null ? [Original] : [Original, Consultation];
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> BlindTransferAsync(
        ProviderCallId callId,
        string destination,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return TransferAsync(callId, null, "blindTransfer", cancellationToken, callId.Value, destination);
    }

    /// <inheritdoc />
    public Task<ProviderOperationResult> AttendedTransferAsync(
        ProviderCallId originalCallId,
        ProviderCallId consultationCallId,
        string destination,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        return TransferAsync(
            originalCallId,
            consultationCallId,
            "attendedTransfer",
            cancellationToken,
            originalCallId.Value,
            consultationCallId.Value,
            destination);
    }

    private async Task<ProviderOperationResult> TransferAsync(
        ProviderCallId originalId,
        ProviderCallId? consultationId,
        string operation,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        Transfer transfer;

        lock (_gate)
        {
            Call? consultation = null;

            if (!_calls.TryGetValue(originalId.Value, out var original) ||
                (consultationId is { } id && !_calls.TryGetValue(id.Value, out consultation)))
            {
                return ProviderOperationResult.Refused(PhoneFailureReason.NotFound, "The call has ended.");
            }

            if (original.Transfer is not null || consultation?.Transfer is not null)
            {
                return ProviderOperationResult.Refused(
                    PhoneFailureReason.InvalidState, "The call is already being transferred.");
            }

            transfer = new Transfer(original, consultation);

            foreach (var call in transfer.Calls)
            {
                call.Transfer = transfer;
            }
        }

        var result = await InvokeAsync(operation, cancellationToken, arguments).ConfigureAwait(false);

        if (!result.Accepted)
        {
            lock (_gate)
            {
                Abandon(transfer);
            }
        }

        return result;
    }

    private void OnEngineEvent(EngineEvent e)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            switch (e.Type)
            {
                case "incoming":
                    var incoming = new Call(e.CallId!, CallDirection.Incoming);
                    _calls[e.CallId!] = incoming;
                    EmitFor(incoming, new IncomingCallEvent(
                        _registration.AccountId, new RemoteParty(e.Number ?? string.Empty, e.Name, null))
                    {
                        RecordingId = RecordingMap.Id(e),
                    });
                    break;

                case "devices":
                    Emit(new ProviderAudioDevicesChangedEvent([.. e.Devices!.Select(ToDevice)]));
                    break;

                case "route":
                    Emit(new ProviderAudioRouteChangedEvent(
                        new AudioDeviceSelection(e.Input, e.Output),
                        e.Message is null
                            ? null
                            : PhoneFailure.Create(PhoneFailureReason.AudioDeviceUnavailable, e.Message)));
                    break;

                case "diagnostic":
                    Emit(new ProviderDiagnosticEvent("webrtc", e.Message ?? string.Empty));
                    break;

                case "state" or "local-hold" or "remote-hold" or "recording" or "transfer" or "ended":
                    if (e.CallId is not null && _calls.TryGetValue(e.CallId, out var call))
                    {
                        OnCallEvent(call, e);
                    }

                    break;

                default:
                    OnRegistrationEvent(e);
                    break;
            }
        }
    }

    private void OnCallEvent(Call call, EngineEvent e)
    {
        switch (e.Type)
        {
            case "state":
                call.Connected |= e.State == CallState.Connected;
                EmitFor(call, new CallStateChangedEvent(e.State!.Value, RemoteParty: null));
                break;

            case "local-hold" or "remote-hold":
                var flag = e.Type == "local-hold" ? HoldState.LocalHeld : HoldState.RemoteHeld;
                var hold = e.Held ? call.Hold | flag : call.Hold & ~flag;

                if (hold != call.Hold)
                {
                    call.Hold = hold;
                    EmitFor(call, new CallHoldStateChangedEvent(hold));
                }

                break;

            case "recording":
                if (RecordingMap.State(e) is { } recording)
                {
                    EmitFor(call, new CallRecordingChangedEvent(recording, RecordingMap.Id(e), RecordingMap.Failure(e)));
                }

                break;

            case "transfer":
                OnTransferEvent(call, e);
                break;

            case "ended":
                OnEnded(call, e);
                break;

            default:
                break;
        }
    }

    private void OnTransferEvent(Call call, EngineEvent e)
    {
        if (call.Transfer is not { } transfer)
        {
            return;
        }

        if (e.Progress == TransferProgress.Failed)
        {
            EmitFor(call, new TransferProgressEvent(TransferProgress.Failed, FailureMap.Create(e)));
            Abandon(transfer);
            return;
        }

        transfer.Accepted = true;
        EmitFor(call, new TransferProgressEvent(e.Progress!.Value, Failure: null));

        foreach (var (ended, _) in transfer.Ended)
        {
            Terminate(ended, transfer.Disposition, failure: null);
        }

        transfer.Ended.Clear();

        if (e.Progress == TransferProgress.Succeeded)
        {
            // Not every PBX hangs up on us afterwards, and our part is over either way.
            foreach (var left in transfer.Calls.Where(left => _calls.ContainsKey(left.Id.Value)))
            {
                Send("hangUp", left.Id.Value);
            }
        }
    }

    /// <summary>The transfer did not happen, so its calls are ordinary calls again.</summary>
    private void Abandon(Transfer transfer)
    {
        foreach (var call in transfer.Calls)
        {
            call.Transfer = null;
        }

        foreach (var (call, e) in transfer.Ended)
        {
            OnEnded(call, e);
        }
    }

    private void OnEnded(Call call, EngineEvent e)
    {
        if (call.Transfer is { } transfer)
        {
            if (transfer.Accepted)
            {
                Terminate(call, transfer.Disposition, failure: null);
                return;
            }

            if (e.Originator == "remote")
            {
                transfer.Ended.Add((call, e));
                return;
            }

            // Our side ended it, so the answer no longer matters, and may never be reported.
            Abandon(transfer);
        }

        var disposition = Disposition(call, e);
        Terminate(call, disposition, disposition == CallDisposition.Failed ? FailureMap.Create(e) : null, e);
    }

    private static CallDisposition Disposition(Call call, EngineEvent e) => e switch
    {
        { Reason: not null } => CallDisposition.Failed,
        { Cause: "Terminated" } => e.Originator == "local" ? CallDisposition.LocalHangUp : CallDisposition.RemoteHangUp,
        _ when call.Connected => CallDisposition.Failed,
        { Cause: "Canceled" } => e.Originator == "local" ? CallDisposition.Cancelled : CallDisposition.Missed,
        { Cause: "Rejected", Originator: "local" } => CallDisposition.Rejected,
        _ => CallDisposition.Failed,
    };

    private void Terminate(Call call, CallDisposition disposition, PhoneFailure? failure, EngineEvent? e = null)
    {
        if (_calls.Remove(call.Id.Value))
        {
            EmitFor(call, new CallTerminatedEvent(disposition, failure, e?.Quality)
            {
                Diagnostics = e is null ? new Dictionary<string, string>() : FailureMap.Diagnostics(e),
            });
        }
    }

    private void EmitFor(Call call, ProviderEvent providerEvent) =>
        Emit(providerEvent with { CallId = call.Id, Token = call.Token });
}
