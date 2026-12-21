// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Receives everything that happens on the phone, one event at a time, in order: what a host needs to build a call
/// history, and what the phone's own user interface reacts to.
/// </summary>
/// <remarks>
/// <para>
/// Register one or more as services; each is given every event. The phone never waits for a listener: each has its
/// own queue, and is handed its next event when it has finished the last. A slow listener delays only itself.
/// </para>
/// <para>
/// In a browser app everything runs on one thread. Await; never block (<c>.Wait()</c>, <c>.Result</c>, locks), and do
/// heavy work on the app's server, not here. A listener is not called on a component's renderer: a component it
/// updates must use <c>InvokeAsync</c>. An exception is logged, and the next event still comes. A listener that falls
/// more than 10,000 events behind loses the oldest, and is told so by <see cref="ListenerFellBehind"/>.
/// </para>
/// </remarks>
public interface IPhoneListener
{
    /// <summary>Handles one event.</summary>
    /// <param name="activity">What happened. Immutable: it may be kept or passed on as it is.</param>
    /// <param name="cancellationToken">Cancelled when the phone shuts down.</param>
    Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken);
}

/// <summary>Something that happened on the phone.</summary>
public abstract record PhoneActivity
{
    /// <summary>When it happened.</summary>
    public required DateTimeOffset At { get; init; }
}

/// <summary>Something that happened to one call.</summary>
/// <param name="Call">The call as it is after this event: its id, line, direction, other party and times.</param>
public abstract record CallActivity(PhoneCallSnapshot Call) : PhoneActivity;

/// <summary>A call began: one comes in, or the agent dials. A refused call begins and ends at once.</summary>
public sealed record CallStarted(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The number the agent dialed is ringing.</summary>
public sealed record CallRinging(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The call was answered, by the agent or by the other party, and they can talk.</summary>
public sealed record CallAnswered(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The call was put on hold.</summary>
/// <param name="Call">The call.</param>
/// <param name="ByOtherParty">True when the other party put it on hold, not the agent.</param>
public sealed record CallHeld(PhoneCallSnapshot Call, bool ByOtherParty) : CallActivity(Call);

/// <summary>The call was taken off hold.</summary>
/// <param name="Call">The call.</param>
/// <param name="ByOtherParty">True when the other party resumed it, not the agent.</param>
public sealed record CallResumed(PhoneCallSnapshot Call, bool ByOtherParty) : CallActivity(Call);

/// <summary>The agent's microphone was muted during the call.</summary>
public sealed record CallMuted(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The agent's microphone was unmuted during the call.</summary>
public sealed record CallUnmuted(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The PBX started recording the call. Its recording id is in <c>Call.Recording.Id</c>.</summary>
public sealed record CallRecordingStarted(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The recording was paused.</summary>
public sealed record CallRecordingPaused(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The recording goes on after a pause.</summary>
public sealed record CallRecordingResumed(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The recording stopped before the call ended.</summary>
public sealed record CallRecordingStopped(PhoneCallSnapshot Call) : CallActivity(Call);

/// <summary>The agent started to transfer the call.</summary>
/// <param name="Call">The call.</param>
/// <param name="Destination">Who it goes to.</param>
/// <param name="Attended">True when the agent talks to them first.</param>
public sealed record CallTransferStarted(PhoneCallSnapshot Call, string Destination, bool Attended) : CallActivity(Call);

/// <summary>The call was transferred. Its <see cref="CallEnded"/> says BlindTransferred or AttendedTransferred.</summary>
public sealed record CallTransferred(PhoneCallSnapshot Call, string Destination, bool Attended) : CallActivity(Call);

/// <summary>A transfer failed. The call stays with the agent.</summary>
public sealed record CallTransferFailed(PhoneCallSnapshot Call, string Destination, bool Attended, PhoneFailure? Failure)
    : CallActivity(Call);

/// <summary>The agent cancelled a transfer after talking to the other person. The call stays with the agent.</summary>
public sealed record CallTransferCancelled(PhoneCallSnapshot Call, string Destination) : CallActivity(Call);

/// <summary>The call ended. <c>Call.Disposition</c> says how, including refused, missed and transferred.</summary>
/// <param name="Call">The call as it ended.</param>
/// <param name="Quality">How well its audio travelled; null when it never connected or nothing was measured.</param>
public sealed record CallEnded(PhoneCallSnapshot Call, CallQuality? Quality) : CallActivity(Call)
{
    /// <summary>How long the parties could talk; zero when the call was never answered.</summary>
    public TimeSpan TalkTime => Call is { ConnectedAt: { } from, EndedAt: { } to } && to > from ? to - from : TimeSpan.Zero;
}

/// <summary>The phone's registration changed: registered, refused, in use elsewhere, stopped and so on.</summary>
public sealed record RegistrationChanged(RegistrationSnapshot Registration) : PhoneActivity;

/// <summary>Do not disturb was switched on or off.</summary>
public sealed record DoNotDisturbChanged(bool Enabled) : PhoneActivity;

/// <summary>Wrap-up began after a call.</summary>
public sealed record WrapUpStarted(WrapUpSnapshot WrapUp) : PhoneActivity;

/// <summary>The agent asked for more wrap-up time.</summary>
public sealed record WrapUpExtended(WrapUpSnapshot WrapUp) : PhoneActivity;

/// <summary>Wrap-up ended, by the agent or by its time running out.</summary>
/// <param name="WrapUp">The wrap-up as it was last, with the calls refused during it.</param>
public sealed record WrapUpEnded(WrapUpSnapshot WrapUp) : PhoneActivity;

/// <summary>The microphones and speakers the browser offers changed.</summary>
public sealed record AudioDevicesChanged(IReadOnlyList<AudioDevice> Devices) : PhoneActivity;

/// <summary>Something the agent should be told, such as a lost speaker.</summary>
public sealed record PhoneNotice(PhoneNoticeSeverity Severity, string Message, PhoneFailure? Failure) : PhoneActivity;

/// <summary>This listener fell too far behind, and missed some events.</summary>
/// <param name="Dropped">How many, oldest first.</param>
public sealed record ListenerFellBehind(int Dropped) : PhoneActivity;
