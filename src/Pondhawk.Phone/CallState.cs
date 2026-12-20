// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Where a call sits in its lifecycle.
/// </summary>
/// <remarks>
/// <para>
/// Hold is deliberately <em>not</em> represented here. See <see cref="HoldState"/> and D-1:
/// a held call is still a connected call, and collapsing hold into the lifecycle would lose the
/// remote-hold and both-held cases that real stacks report.
/// </para>
/// <para><see cref="Disconnected"/> and <see cref="Failed"/> are terminal.</para>
/// </remarks>
public enum CallState
{
    /// <summary>Allocated but not yet signalled.</summary>
    Created = 0,

    /// <summary>An inbound call is alerting locally and has not been answered.</summary>
    IncomingRinging = 1,

    /// <summary>An outbound call has been submitted and no response has arrived.</summary>
    OutgoingDialing = 2,

    /// <summary>An outbound call is alerting at the far end.</summary>
    OutgoingRinging = 3,

    /// <summary>Media is flowing before the call is answered.</summary>
    EarlyMedia = 4,

    /// <summary>Answered, with media negotiation still completing.</summary>
    Connecting = 5,

    /// <summary>Established. Consult <see cref="HoldState"/> for whether audio is flowing.</summary>
    Connected = 6,

    /// <summary>Teardown has begun.</summary>
    Disconnecting = 7,

    /// <summary>Terminal. The call ended normally.</summary>
    Disconnected = 8,

    /// <summary>Terminal. The call ended abnormally; consult the associated failure.</summary>
    Failed = 9
}

/// <summary>
/// Which parties have placed an established call on hold.
/// </summary>
/// <remarks>
/// A flags enum because hold is not exclusive: both endpoints can hold the same call at once.
/// <c>LocalHeld | RemoteHeld</c> is the both-held case that Ozeki names <c>InactiveHeld</c> and
/// that PortSIP expresses by combining a local hold with an <c>onRemoteHold</c> event.
/// </remarks>
[Flags]
public enum HoldState
{
    /// <summary>Neither endpoint is holding the call.</summary>
    None = 0,

    /// <summary>This endpoint has placed the call on hold.</summary>
    LocalHeld = 1,

    /// <summary>The far end has placed the call on hold.</summary>
    RemoteHeld = 2
}

/// <summary>
/// A command that has been accepted for a call but whose outcome has not yet been confirmed by a
/// provider event.
/// </summary>
/// <remarks>
/// This is what "pending" actually means: an operation in flight, not a position in the call's
/// lifecycle. Keeping it separate from <see cref="CallState"/> is why that enum has ten members
/// rather than fourteen.
/// </remarks>
public enum CallOperation
{
    /// <summary>No command is in flight.</summary>
    None = 0,

    /// <summary>An answer has been requested.</summary>
    Answering = 1,

    /// <summary>A hold has been requested.</summary>
    Holding = 2,

    /// <summary>A resume has been requested.</summary>
    Resuming = 3,

    /// <summary>A transfer is in progress on this call.</summary>
    Transferring = 4,

    /// <summary>A hang-up or rejection has been requested.</summary>
    Disconnecting = 5
}

/// <summary>Which party originated a call.</summary>
public enum CallDirection
{
    /// <summary>The call arrived from the network.</summary>
    Incoming = 0,

    /// <summary>The call was placed by this endpoint.</summary>
    Outgoing = 1
}

/// <summary>How a call ended, for presentation and reporting.</summary>
public enum CallDisposition
{
    /// <summary>The call has not ended.</summary>
    None = 0,

    /// <summary>Ended by the local user.</summary>
    LocalHangUp = 1,

    /// <summary>Ended by the far end.</summary>
    RemoteHangUp = 2,

    /// <summary>The user explicitly declined an inbound call.</summary>
    Rejected = 3,

    /// <summary>An outbound call was cancelled before it was answered.</summary>
    Cancelled = 4,

    /// <summary>An inbound call was never answered.</summary>
    Missed = 5,

    /// <summary>The call left this endpoint by blind transfer.</summary>
    BlindTransferred = 6,

    /// <summary>The call left this endpoint by attended transfer.</summary>
    AttendedTransferred = 7,

    /// <summary>The call ended abnormally; consult the associated failure.</summary>
    Failed = 8,

    /// <summary>
    /// An inbound call was refused because every line was occupied.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="Rejected"/> because a consumer building call history needs to tell
    /// "the agent declined this" from "the phone had no room for it" — they say different things
    /// about the agent and about the staffing.
    /// </remarks>
    RefusedBusy = 9,

    /// <summary>An inbound call was refused because do-not-disturb was on.</summary>
    RefusedDoNotDisturb = 10,

    /// <summary>An inbound call was refused because the agent was finishing the work of the call before.</summary>
    RefusedWrapUp = 11
}
