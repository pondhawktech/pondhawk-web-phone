// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// Wrap-up: after an outside call the agent gets some time to finish its work, and new calls are
/// refused until that time is over.
/// </summary>
internal sealed partial class PhoneCoordinator
{
    private WrapUpSnapshot? _wrapUp;

    /// <summary>The outside call that ended while another call went on, so its wrap-up must wait.</summary>
    private CallId? _wrapUpOwed;

    /// <summary>
    /// Starts wrap-up once the last call is over. While another call goes on, the agent is still
    /// busy, so the time starts when that one ends.
    /// </summary>
    private void StartWrapUpAfter(CallEntry ended)
    {
        if (_options.WrapUp.Duration <= TimeSpan.Zero)
        {
            return;
        }

        if (ended.ConnectedAt is not null && IsOutside(ended.RemoteParty.Number))
        {
            _wrapUpOwed = ended.Id;
        }

        if (_wrapUpOwed is not { } callId || _calls.Values.Any(static call => !call.IsTerminal))
        {
            return;
        }

        _wrapUpOwed = null;

        // A call made during wrap-up must not take away time that the agent asked for.
        var endsAt = _time.GetUtcNow() + _options.WrapUp.Duration;
        SetWrapUp(new WrapUpSnapshot(callId, _wrapUp is { } current && current.EndsAt > endsAt ? current.EndsAt : endsAt));
    }

    private void HandleExtendWrapUp(ExtendWrapUpCommand command, SubmitCommandMessage message)
    {
        if (_wrapUp is not { } wrapUp)
        {
            Reject(message, PhoneFailureReason.InvalidState, "Wrap-up is over.");
            return;
        }

        SetWrapUp(wrapUp with { EndsAt = wrapUp.EndsAt + _options.WrapUp.Extension }, command.Id);
        Accept(message);
    }

    private void SetWrapUp(WrapUpSnapshot? wrapUp, CommandId? causedBy = null)
    {
        if (_wrapUp == wrapUp)
        {
            return;
        }

        _wrapUp = wrapUp;

        if (wrapUp is not null)
        {
            // Only the timer of the wrap-up that is still in force may end it. Comparing with the
            // clock would be wrong: a browser may fire a timer slightly early, and nothing would
            // try again.
            ScheduleOnce(wrapUp.EndsAt - _time.GetUtcNow(), () =>
            {
                if (ReferenceEquals(_wrapUp, wrapUp))
                {
                    SetWrapUp(null);
                }
            });
        }

        Emit(new WrapUpChangedEvent(wrapUp), causedBy);
    }

    /// <summary>Refuses a call without a line, as do-not-disturb does, so a queue tries its next agent.</summary>
    private void RefuseForWrapUp(CallEntry call, ProviderCallId providerCallId)
    {
        CoreLog.RefusedWrapUp(_logger, call.RemoteParty.Number);
        Emit(new CallAddedEvent(call.ToSnapshot()));
        EndCall(call, CallDisposition.RefusedWrapUp, failure: null);
        RefuseAtProvider(providerCallId, _options.DoNotDisturb.RefuseWith);

        if (_wrapUp is { } wrapUp)
        {
            SetWrapUp(wrapUp with { Refused = wrapUp.Refused + 1 });
        }
    }

    private bool IsOutside(string number) =>
        number.Length == 0
        || number.Count(char.IsAsciiDigit) >= _options.WrapUp.ShortestOutsideNumber
        || number.Any(char.IsAsciiLetter);
}
