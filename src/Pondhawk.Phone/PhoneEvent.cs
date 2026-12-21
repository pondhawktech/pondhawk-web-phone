// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Something the phone asserts has happened. Events, not command replies, establish authoritative
/// state.
/// </summary>
/// <remarks>
/// Every event carries the phone instance it came from and its position in that run's journal, so
/// a reconnecting client can tell resumption from a restart.
/// </remarks>
internal abstract record PhoneEvent
{
    /// <summary>The phone run that emitted this event.</summary>
    /// <remarks>Assigned by the journal when the event is appended. Do not set.</remarks>
    public HostInstanceId HostInstanceId { get; init; }

    /// <summary>This event's position in the phone's journal.</summary>
    /// <remarks>Assigned by the journal when the event is appended. Do not set.</remarks>
    public EventSequence Sequence { get; init; }

    /// <summary>When the event occurred.</summary>
    /// <remarks>Assigned by the journal when the event is appended. Do not set.</remarks>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>The command that caused this event, when it was caused by one.</summary>
    /// <remarks>Assigned by the journal when the event is appended. Do not set.</remarks>
    public CommandId? CausedBy { get; init; }
}

/// <summary>A registration changed state.</summary>
/// <param name="Registration">The new registration state.</param>
internal sealed record RegistrationChangedEvent(RegistrationSnapshot Registration) : PhoneEvent;

/// <summary>A call was created, either by dialling or by arriving from the network.</summary>
/// <param name="Call">The new call.</param>
internal sealed record CallAddedEvent(PhoneCallSnapshot Call) : PhoneEvent;

/// <summary>A call changed in any respect: lifecycle, hold, pending operation or audio ownership.</summary>
/// <param name="Call">The call's new state.</param>
internal sealed record CallChangedEvent(PhoneCallSnapshot Call) : PhoneEvent;

/// <summary>A call reached a terminal state.</summary>
/// <param name="Call">The call's final state.</param>
internal sealed record CallEndedEvent(PhoneCallSnapshot Call) : PhoneEvent;

/// <summary>A call was removed from presentation after its retention period elapsed.</summary>
/// <param name="CallId">The call that is no longer being presented.</param>
internal sealed record CallRemovedEvent(CallId CallId) : PhoneEvent;

/// <summary>A line appearance changed.</summary>
/// <param name="Line">The line's new state.</param>
internal sealed record LineChangedEvent(PhoneLineSnapshot Line) : PhoneEvent;

/// <summary>A blind transfer changed state.</summary>
/// <param name="Transfer">The transfer's new state.</param>
internal sealed record BlindTransferChangedEvent(BlindTransferSnapshot Transfer) : PhoneEvent;

/// <summary>An attended-transfer workflow changed state.</summary>
/// <param name="Transfer">The workflow's new state.</param>
internal sealed record AttendedTransferChangedEvent(AttendedTransferSnapshot Transfer) : PhoneEvent;

/// <summary>The microphone mute setting changed.</summary>
/// <param name="IsMuted">Whether the microphone is now muted.</param>
internal sealed record MuteChangedEvent(bool IsMuted) : PhoneEvent;

/// <summary>
/// Do-not-disturb was switched on or off, or refused another call while on.
/// </summary>
/// <remarks>
/// Carries the count so a consumer tracking state from events alone stays in step without having
/// to re-read a snapshot every time a call is turned away.
/// </remarks>
/// <param name="Enabled">Whether inbound calls are being refused.</param>
/// <param name="MissedWhileEnabled">
/// How many calls have been refused since it was switched on. Zero whenever it is switched off or
/// on, since each session counts afresh.
/// </param>
internal sealed record DoNotDisturbChangedEvent(bool Enabled, int MissedWhileEnabled) : PhoneEvent;

/// <summary>Wrap-up started, got more time, or ended.</summary>
/// <param name="WrapUp">The wrap-up in progress, or <see langword="null"/> when it ended.</param>
internal sealed record WrapUpChangedEvent(WrapUpSnapshot? WrapUp) : PhoneEvent;

/// <summary>The set of available audio devices changed.</summary>
/// <param name="Devices">The devices now available.</param>
internal sealed record AudioDevicesChangedEvent(IReadOnlyList<AudioDevice> Devices) : PhoneEvent;

/// <summary>The devices actually in use changed, whether by selection or by fallback.</summary>
/// <param name="Devices">The devices now in effect.</param>
/// <param name="Failure">
/// Set when the change was a forced fallback rather than a selection — for example, the chosen
/// headset was unplugged.
/// </param>
internal sealed record AudioRouteChangedEvent(
    EffectiveAudioDevices Devices,
    PhoneFailure? Failure) : PhoneEvent;

/// <summary>
/// The phone is telling the client something it must surface to the user, such as calls having
/// been lost across a restart.
/// </summary>
/// <param name="Severity">How serious the notice is.</param>
/// <param name="Message">What to tell the user.</param>
/// <param name="Failure">The underlying normalized failure, when there is one.</param>
internal sealed record PhoneNoticeEvent(
    PhoneNoticeSeverity Severity,
    string Message,
    PhoneFailure? Failure) : PhoneEvent;

/// <summary>
/// Everything observed before this event is void. The carried snapshot replaces it.
/// </summary>
/// <remarks>
/// <para>
/// Raised by the client, not the phone. It occurs when the connection was re-established against
/// state the client could not resume — a restart, a journal gap — or when a reader fell
/// behind its own buffer and was resynchronized from the client's current snapshot.
/// </para>
/// <para>
/// A consumer maintaining its own projection from events <b>must</b> rebuild it here. Delivering
/// this in the event stream rather than as a side-channel is deliberate: a consumer cannot fail to
/// notice an event it is already reading, but it can easily fail to poll a property.
/// </para>
/// </remarks>
/// <param name="Snapshot">The state that replaces everything previously observed.</param>
/// <param name="Reason">Why resynchronization was necessary.</param>
internal sealed record PhoneResynchronizedEvent(
    PhoneSnapshot Snapshot,
    ResynchronizationReason Reason) : PhoneEvent;

/// <summary>Why a client had to resynchronize.</summary>
internal enum ResynchronizationReason
{
    /// <summary>The client connected for the first time.</summary>
    InitialConnection = 0,

    /// <summary>The connection was re-established and the previous position could be resumed.</summary>
    Reconnected = 1,

    /// <summary>
    /// The phone is a different run than before. Every identifier the client held is stale, and any
    /// calls it was presenting are gone.
    /// </summary>
    HostRestarted = 2,

    /// <summary>The phone no longer retained the client's position in its journal.</summary>
    JournalGap = 3,

    /// <summary>
    /// This reader fell behind its own buffer. The connection was unaffected and other readers are
    /// unaffected.
    /// </summary>
    ReaderFellBehind = 4
}

/// <summary>How serious a <see cref="PhoneNoticeEvent"/> is.</summary>
public enum PhoneNoticeSeverity
{
    /// <summary>Informational.</summary>
    Information = 0,

    /// <summary>Something degraded but the phone remains usable.</summary>
    Warning = 1,

    /// <summary>Something failed that the user must know about.</summary>
    Error = 2
}
