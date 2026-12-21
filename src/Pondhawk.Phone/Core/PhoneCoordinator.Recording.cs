// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// Recording. The PBX records; the phone asks, and shows only what the PBX says is true.
/// </summary>
internal sealed partial class PhoneCoordinator
{
    private readonly Dictionary<CallId, RecordingRequest> _recordingRequests = [];

    private sealed record RecordingRequest(bool On);

    private void HandleSetRecording(SetRecordingCommand command, SubmitCommandMessage message)
    {
        if (!TryResolveCall(message, command.CallId, out var call))
        {
            return;
        }

        // Before the PBX has said that it can record, the request would act as a key press, and
        // could end the call.
        if (call.State != CallState.Connected || call.Recording.State == RecordingState.Unavailable)
        {
            Reject(message, PhoneFailureReason.InvalidState, "This call cannot be recorded now.");
            return;
        }

        if (call.Recording.IsPending)
        {
            Reject(message, PhoneFailureReason.InvalidState, "The PBX is still answering the last request.");
            return;
        }

        RequestRecording(call, command.On, command.Id);
        Accept(message);
    }

    private void RequestRecording(CallEntry call, bool on, CommandId? causedBy = null)
    {
        if (call.ProviderCallId is not { } providerCallId)
        {
            return;
        }

        call.MayStartRecording = false;
        var request = new RecordingRequest(on);
        _recordingRequests[call.Id] = request;

        // Armed before anything is emitted, as when a call ends.
        ScheduleOnce(_options.Deadlines.Recording, () => HandleRecordingUnanswered(call, request));

        call.Recording = call.Recording with { IsPending = true };
        EmitCallChanged(call, causedBy);

        // A refusal needs no handling of its own: nothing was sent, so no answer comes.
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await _provider.SetRecordingAsync(providerCallId, on, _shutdown.Token).ConfigureAwait(false);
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

    private void HandleRecordingChanged(CallRecordingChangedEvent changed)
    {
        if (Resolve(changed) is not { IsTerminal: false } call)
        {
            return;
        }

        var before = call.Recording;
        var id = changed.RecordingId ?? before.Id;
        var exists = changed.State is RecordingState.Recording or RecordingState.Paused || (before.Exists && id == before.Id);

        // The PBX also reports changes that nobody here asked for. Only one that gives what was
        // asked, or says why not, is the answer.
        var answered = _recordingRequests.TryGetValue(call.Id, out var request) &&
            (changed.Failure is not null || (changed.State == RecordingState.Recording) == request.On);

        if (answered)
        {
            _recordingRequests.Remove(call.Id);
        }

        call.Recording = new CallRecordingSnapshot(
            id,
            _options.Recording.Enabled ? changed.State : RecordingState.Unavailable,
            IsPending: before.IsPending && !answered,
            exists);

        if (call.Recording != before)
        {
            EmitCallChanged(call);
        }

        if (answered && changed.Failure is { } failure)
        {
            var stillOn = changed.State == RecordingState.Recording;
            EmitNotice(
                stillOn ? PhoneNoticeSeverity.Error : PhoneNoticeSeverity.Warning,
                stillOn ? "Recording could not be paused. The call is still being recorded." : $"The call is not being recorded. {failure.Message}",
                failure);
        }

        StartRecordingByItself(call);
    }

    /// <summary>
    /// The PBX said nothing. A recording that was on goes on, so the phone must not claim either way.
    /// </summary>
    private void HandleRecordingUnanswered(CallEntry call, RecordingRequest request)
    {
        if (!_recordingRequests.TryGetValue(call.Id, out var current) || !ReferenceEquals(current, request))
        {
            return;
        }

        _recordingRequests.Remove(call.Id);

        if (call.IsTerminal)
        {
            return;
        }

        CoreLog.RecordingUnanswered(_logger, call.Id);
        call.Recording = call.Recording with { State = RecordingState.Unknown, IsPending = false };
        EmitCallChanged(call);
        EmitNotice(
            request.On ? PhoneNoticeSeverity.Warning : PhoneNoticeSeverity.Error,
            request.On
                ? "The PBX did not answer, so this call may not be recorded."
                : "The PBX did not answer, so this call may still be recorded.");
    }

    private void StartRecordingByItself(CallEntry call)
    {
        // The PBX can say it is ready just before the call counts as connected, or just after.
        if (!call.MayStartRecording || call.State != CallState.Connected || call.Recording.State != RecordingState.Ready)
        {
            return;
        }

        call.MayStartRecording = false;

        try
        {
            if (!_options.Recording.StartsByItself(call.ToSnapshot()))
            {
                return;
            }
        }
        catch (Exception exception)
        {
            CoreLog.RecordingRuleThrew(_logger, call.Id, exception);
            return;
        }

        RequestRecording(call, on: true);
    }
}
