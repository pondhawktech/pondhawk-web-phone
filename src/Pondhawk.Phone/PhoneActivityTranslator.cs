// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Turns the phone's state changes into what happened. The state says "this call is held now"; a call history wants
/// "the call was held at 10:04". One translator per listener, so each starts from the phone as it is when it starts.
/// </summary>
/// <remarks>Not thread-safe: one reader calls it, one event at a time.</remarks>
internal sealed class PhoneActivityTranslator
{
    private readonly Dictionary<CallId, PhoneCallSnapshot> _calls = [];
    private readonly HashSet<CallId> _ended = [];
    private readonly Dictionary<CallId, PhoneCallSnapshot> _last = [];
    private readonly HashSet<CallId> _rang = [];
    private readonly Dictionary<CallId, BlindTransferState> _blind = [];
    private readonly Dictionary<TransferId, AttendedTransferState> _attended = [];
    private readonly Dictionary<AccountId, RegistrationSnapshot> _registrations = [];
    private bool _muted;
    private bool _doNotDisturb;
    private WrapUpSnapshot? _wrapUp;

    public IReadOnlyList<PhoneActivity> Translate(PhoneEvent phoneEvent)
    {
        ArgumentNullException.ThrowIfNull(phoneEvent);

        var found = new List<PhoneActivity>();
        var at = phoneEvent.Timestamp;

        switch (phoneEvent)
        {
            case CallAddedEvent added:
                OnCall(added.Call, at, found);
                break;
            case CallChangedEvent changed:
                OnCall(changed.Call, at, found);
                break;
            case CallEndedEvent ended:
                OnCall(ended.Call, at, found);
                break;
            case CallRemovedEvent removed:
                Forget(removed.CallId);
                break;
            case MuteChangedEvent mute:
                OnMute(mute.IsMuted, at, found);
                break;
            case BlindTransferChangedEvent blind:
                OnBlindTransfer(blind.Transfer, at, found);
                break;
            case AttendedTransferChangedEvent attended:
                OnAttendedTransfer(attended.Transfer, at, found);
                break;
            case RegistrationChangedEvent registration:
                OnRegistration(registration.Registration, at, found);
                break;
            case DoNotDisturbChangedEvent doNotDisturb:
                OnDoNotDisturb(doNotDisturb.Enabled, at, found);
                break;
            case WrapUpChangedEvent wrapUp:
                OnWrapUp(wrapUp.WrapUp, at, found);
                break;
            case AudioDevicesChangedEvent devices:
                found.Add(new AudioDevicesChanged(devices.Devices) { At = at });
                break;
            case PhoneNoticeEvent notice:
                found.Add(new PhoneNotice(notice.Severity, notice.Message, notice.Failure) { At = at });
                break;
            case AudioRouteChangedEvent { Failure: { } failure }:
                found.Add(new PhoneNotice(PhoneNoticeSeverity.Warning, failure.Message, failure) { At = at });
                break;
            case PhoneResynchronizedEvent resynchronized:
                OnSnapshot(resynchronized.Snapshot, at, found);
                break;
            default:
                break;
        }

        return found;
    }

    // Whatever this translator missed, it learns from the whole state: at the start, and after the phone's own
    // reader fell behind.
    private void OnSnapshot(PhoneSnapshot snapshot, DateTimeOffset at, List<PhoneActivity> found)
    {
        foreach (var registration in snapshot.Registrations)
        {
            OnRegistration(registration, at, found);
        }

        OnDoNotDisturb(snapshot.DoNotDisturb, at, found);
        OnWrapUp(snapshot.WrapUp, at, found);

        foreach (var call in snapshot.Calls)
        {
            OnCall(call, at, found);
        }

        // A call that is gone ended unseen. Its end is the best this listener can know.
        foreach (var gone in _calls.Values.Where(known => snapshot.Calls.All(call => call.Id != known.Id)).ToList())
        {
            found.Add(new CallEnded(gone, gone.Quality) { At = at });
            Forget(gone.Id);
        }

        OnMute(snapshot.IsMuted, at, found);

        foreach (var transfer in snapshot.BlindTransfers)
        {
            OnBlindTransfer(transfer, at, found);
        }

        foreach (var transfer in snapshot.AttendedTransfers)
        {
            OnAttendedTransfer(transfer, at, found);
        }
    }

    private void OnCall(PhoneCallSnapshot now, DateTimeOffset at, List<PhoneActivity> found)
    {
        if (_ended.Contains(now.Id))
        {
            return;
        }

        if (!_calls.TryGetValue(now.Id, out var before))
        {
            found.Add(new CallStarted(now) { At = at });
        }

        if (now is { Direction: CallDirection.Outgoing, State: CallState.OutgoingRinging or CallState.EarlyMedia }
            && _rang.Add(now.Id))
        {
            found.Add(new CallRinging(now) { At = at });
        }

        if (now.ConnectedAt is not null && before?.ConnectedAt is null)
        {
            found.Add(new CallAnswered(now) { At = at });
        }

        OnHold(before?.HoldState ?? HoldState.None, now, at, found);
        OnRecording(before?.Recording.State ?? RecordingState.Unavailable, now, at, found);

        if (now.IsTerminal)
        {
            found.Add(new CallEnded(now, now.Quality) { At = at });
            _calls.Remove(now.Id);
            _ended.Add(now.Id);
            _last[now.Id] = now;
        }
        else
        {
            _calls[now.Id] = now;
        }
    }

    private static void OnHold(HoldState before, PhoneCallSnapshot now, DateTimeOffset at, List<PhoneActivity> found)
    {
        foreach (var (side, byOtherParty) in new[] { (HoldState.LocalHeld, false), (HoldState.RemoteHeld, true) })
        {
            var was = before.HasFlag(side);
            var isHeld = now.HoldState.HasFlag(side);
            if (isHeld && !was)
            {
                found.Add(new CallHeld(now, byOtherParty) { At = at });
            }
            else if (was && !isHeld && !now.IsTerminal)
            {
                found.Add(new CallResumed(now, byOtherParty) { At = at });
            }
        }
    }

    private static void OnRecording(RecordingState before, PhoneCallSnapshot now, DateTimeOffset at, List<PhoneActivity> found)
    {
        var state = now.Recording.State;
        PhoneActivity? activity = (before, state) switch
        {
            _ when before == state => null,
            (RecordingState.Paused, RecordingState.Recording) => new CallRecordingResumed(now) { At = at },
            (_, RecordingState.Recording) => new CallRecordingStarted(now) { At = at },
            (RecordingState.Recording, RecordingState.Paused) => new CallRecordingPaused(now) { At = at },
            (RecordingState.Recording or RecordingState.Paused, _) when !now.IsTerminal => new CallRecordingStopped(now) { At = at },
            _ => null,
        };

        if (activity is not null)
        {
            found.Add(activity);
        }
    }

    // Mute is the agent's microphone, not a call's, so it is told for each call the agent is talking on.
    private void OnMute(bool muted, DateTimeOffset at, List<PhoneActivity> found)
    {
        if (muted == _muted)
        {
            return;
        }

        _muted = muted;
        foreach (var call in _calls.Values.Where(call => call.State == CallState.Connected))
        {
            found.Add(muted ? new CallMuted(call) { At = at } : new CallUnmuted(call) { At = at });
        }
    }

    private void OnBlindTransfer(BlindTransferSnapshot transfer, DateTimeOffset at, List<PhoneActivity> found)
    {
        var known = _blind.TryGetValue(transfer.CallId, out var before);
        if (known && before == transfer.State)
        {
            return;
        }

        _blind[transfer.CallId] = transfer.State;
        if (Call(transfer.CallId) is not { } call)
        {
            return;
        }

        if (!known || IsOver(before))
        {
            found.Add(new CallTransferStarted(call, transfer.Destination, Attended: false) { At = at });
        }

        switch (transfer.State)
        {
            case BlindTransferState.Succeeded:
                found.Add(new CallTransferred(call, transfer.Destination, Attended: false) { At = at });
                break;
            case BlindTransferState.Failed or BlindTransferState.TimedOut:
                found.Add(new CallTransferFailed(call, transfer.Destination, Attended: false, transfer.Failure) { At = at });
                break;
            default:
                break;
        }

        static bool IsOver(BlindTransferState state) =>
            state is BlindTransferState.Succeeded or BlindTransferState.Failed or BlindTransferState.TimedOut;
    }

    private void OnAttendedTransfer(AttendedTransferSnapshot transfer, DateTimeOffset at, List<PhoneActivity> found)
    {
        var known = _attended.TryGetValue(transfer.Id, out var before);
        if (known && before == transfer.State)
        {
            return;
        }

        _attended[transfer.Id] = transfer.State;
        if (Call(transfer.OriginalCallId) is not { } call)
        {
            return;
        }

        if (!known)
        {
            found.Add(new CallTransferStarted(call, transfer.Destination, Attended: true) { At = at });
        }

        switch (transfer.State)
        {
            case AttendedTransferState.Completed:
                found.Add(new CallTransferred(call, transfer.Destination, Attended: true) { At = at });
                break;
            case AttendedTransferState.Cancelled:
                found.Add(new CallTransferCancelled(call, transfer.Destination) { At = at });
                break;
            case AttendedTransferState.Failed:
                found.Add(new CallTransferFailed(call, transfer.Destination, Attended: true, transfer.Failure) { At = at });
                break;
            default:
                break;
        }
    }

    private void OnRegistration(RegistrationSnapshot registration, DateTimeOffset at, List<PhoneActivity> found)
    {
        if (_registrations.TryGetValue(registration.AccountId, out var before)
            && before.State == registration.State
            && before.Failure?.Reason == registration.Failure?.Reason)
        {
            return;
        }

        _registrations[registration.AccountId] = registration;
        found.Add(new RegistrationChanged(registration) { At = at });
    }

    private void OnDoNotDisturb(bool enabled, DateTimeOffset at, List<PhoneActivity> found)
    {
        if (enabled != _doNotDisturb)
        {
            _doNotDisturb = enabled;
            found.Add(new DoNotDisturbChanged(enabled) { At = at });
        }
    }

    private void OnWrapUp(WrapUpSnapshot? now, DateTimeOffset at, List<PhoneActivity> found)
    {
        var before = _wrapUp;
        _wrapUp = now;

        if (before is not null && (now is null || now.CallId != before.CallId))
        {
            found.Add(new WrapUpEnded(before) { At = at });
        }

        if (now is not null && (before is null || now.CallId != before.CallId))
        {
            found.Add(new WrapUpStarted(now) { At = at });
        }
        else if (now is not null && before is not null && now.EndsAt > before.EndsAt)
        {
            found.Add(new WrapUpExtended(now) { At = at });
        }
    }

    // A transfer can be told after its call ended, so an ended call is still known until the phone removes it.
    private PhoneCallSnapshot? Call(CallId id) =>
        _calls.TryGetValue(id, out var call) ? call : _last.GetValueOrDefault(id);

    private void Forget(CallId id)
    {
        _calls.Remove(id);
        _ended.Remove(id);
        _rang.Remove(id);
        _blind.Remove(id);
        _last.Remove(id);
    }
}
