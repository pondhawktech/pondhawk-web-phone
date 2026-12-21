// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>What a line appearance is presenting.</summary>
public enum LineState
{
    /// <summary>Nothing is on this line.</summary>
    Idle = 0,

    /// <summary>A call is alerting on this line.</summary>
    Ringing = 1,

    /// <summary>A call is in progress on this line.</summary>
    Active = 2,

    /// <summary>A call on this line is held.</summary>
    Held = 3,

    /// <summary>A terminated call is still being presented before the line clears.</summary>
    Clearing = 4
}

/// <summary>The remote party of a call, as far as it is known.</summary>
/// <param name="Number">The dialable number or extension.</param>
/// <param name="DisplayName">The display name supplied by the network, when present.</param>
/// <param name="Uri">The full address of record, for diagnostics and CRM lookup.</param>
public sealed record RemoteParty(string Number, string? DisplayName, string? Uri);

/// <summary>Whether the PBX is recording a call.</summary>
public enum RecordingState
{
    /// <summary>The call cannot be recorded now, or the app does not allow recording.</summary>
    Unavailable = 0,

    /// <summary>The call can be recorded, and no recording has started.</summary>
    Ready = 1,

    /// <summary>The PBX is recording.</summary>
    Recording = 2,

    /// <summary>The recording is paused. What is said now is not in it.</summary>
    Paused = 3,

    /// <summary>The PBX did not answer the last request, so the call may or may not be recorded.</summary>
    Unknown = 4
}

/// <summary>The recording of one call, which the PBX makes and keeps.</summary>
/// <param name="Id">
/// The id that the phone, the PBX and the finished recording share. Save it with the app's own
/// record, such as a ticket. It is known when an incoming call rings, or when an outgoing call is
/// answered, and it changes after an attended transfer: the second agent's call gets the caller's id.
/// </param>
/// <param name="State">What the PBX last said.</param>
/// <param name="IsPending">Whether the PBX has still to answer a request.</param>
/// <param name="Exists">
/// Whether something was recorded under <paramref name="Id"/>, so a file will follow when the call ends.
/// </param>
public sealed record CallRecordingSnapshot(string? Id, RecordingState State, bool IsPending, bool Exists);

/// <summary>One call, as the phone authoritatively sees it.</summary>
/// <remarks>
/// This record is what a consumer building its own call history persists. It is deliberately
/// self-contained: the terminal event carries everything needed to write a complete history row
/// without having observed the rest of the call.
/// </remarks>
/// <param name="Id">Identifies the call.</param>
/// <param name="AccountId">The agent identity that placed or received the call.</param>
/// <param name="LineNumber">The line appearance holding this call, when it holds one.</param>
/// <param name="Direction">Which party originated the call.</param>
/// <param name="State">Where the call sits in its lifecycle.</param>
/// <param name="HoldState">Which parties have the call on hold.</param>
/// <param name="PendingOperation">A command in flight for this call, if any.</param>
/// <param name="OwnsLocalAudio">
/// Whether this call owns the local microphone and speaker. At most one call may do so.
/// </param>
/// <param name="RemoteParty">The far end.</param>
/// <param name="StartedAt">When the call was created.</param>
/// <param name="ConnectedAt">When the call was answered, if it was.</param>
/// <param name="EndedAt">When the call reached a terminal state, if it has.</param>
/// <param name="Disposition">How the call ended.</param>
/// <param name="Failure">The normalized failure, when the call failed.</param>
/// <param name="Recording">The recording of this call.</param>
/// <param name="Quality">How well its audio travelled; set when a connected call ends and it was measured.</param>
public sealed record PhoneCallSnapshot(
    CallId Id,
    AccountId AccountId,
    int? LineNumber,
    CallDirection Direction,
    CallState State,
    HoldState HoldState,
    CallOperation PendingOperation,
    bool OwnsLocalAudio,
    RemoteParty RemoteParty,
    DateTimeOffset StartedAt,
    DateTimeOffset? ConnectedAt,
    DateTimeOffset? EndedAt,
    CallDisposition Disposition,
    PhoneFailure? Failure,
    CallRecordingSnapshot Recording,
    CallQuality? Quality = null)
{
    /// <summary>Whether the call has reached a terminal state.</summary>
    public bool IsTerminal => State is CallState.Disconnected or CallState.Failed;

    /// <summary>Whether audio is flowing, which requires a connected call that nobody is holding.</summary>
    public bool IsAudible => State == CallState.Connected && HoldState == HoldState.None;
}

/// <summary>One line appearance.</summary>
/// <param name="Number">The line number. Lines are 1 and 2 in release 1.</param>
/// <param name="CallId">The call presented on this line, if any.</param>
/// <param name="State">What the line is presenting.</param>
/// <param name="OwnsLocalAudio">Whether the call on this line owns local audio.</param>
public sealed record PhoneLineSnapshot(
    int Number,
    CallId? CallId,
    LineState State,
    bool OwnsLocalAudio);

/// <summary>Whether the phone takes a new incoming call.</summary>
public enum PhoneAvailability
{
    /// <summary>Incoming calls ring.</summary>
    Available = 0,

    /// <summary>The agent is finishing the work of the call before. Incoming calls are refused.</summary>
    WrapUp = 1,

    /// <summary>The agent asked not to be disturbed. Incoming calls are refused.</summary>
    DoNotDisturb = 2
}

/// <summary>The time an agent has after a call to finish its work, with no new calls.</summary>
/// <param name="CallId">The call that ended.</param>
/// <param name="EndsAt">When the phone takes calls again by itself.</param>
/// <param name="Refused">Calls refused during this wrap-up: callers who waited.</param>
public sealed record WrapUpSnapshot(CallId CallId, DateTimeOffset EndsAt, int Refused = 0);

/// <summary>
/// The complete authoritative state of the phone at one instant.
/// </summary>
/// <remarks>
/// A client hydrates from this and then applies events. <see cref="Sequence"/> is the journal
/// position this snapshot reflects: applying events at or below it would double-count.
/// </remarks>
/// <param name="HostInstanceId">The phone run this snapshot came from.</param>
/// <param name="Sequence">The journal position this snapshot reflects.</param>
/// <param name="Timestamp">When the snapshot was taken.</param>
/// <param name="Registrations">Registration state per agent identity.</param>
/// <param name="Lines">The line appearances.</param>
/// <param name="Calls">Every call the phone is tracking, including recently terminated ones.</param>
/// <param name="AttendedTransfers">Attended-transfer workflows in progress.</param>
/// <param name="BlindTransfers">Blind transfers in progress.</param>
/// <param name="IsMuted">Whether the local microphone is muted.</param>
/// <param name="DoNotDisturb">Whether inbound calls are being refused.</param>
/// <param name="MissedWhileDoNotDisturb">
/// How many calls have been refused since do-not-disturb was switched on. Reset to zero when it is
/// switched off — the calls themselves remain in the event stream, so a consumer keeping history
/// loses nothing.
/// </param>
/// <param name="WrapUp">The wrap-up in progress, if there is one.</param>
/// <param name="AudioDevices">The devices currently in effect.</param>
public sealed record PhoneSnapshot(
    HostInstanceId HostInstanceId,
    EventSequence Sequence,
    DateTimeOffset Timestamp,
    IReadOnlyList<RegistrationSnapshot> Registrations,
    IReadOnlyList<PhoneLineSnapshot> Lines,
    IReadOnlyList<PhoneCallSnapshot> Calls,
    IReadOnlyList<AttendedTransferSnapshot> AttendedTransfers,
    IReadOnlyList<BlindTransferSnapshot> BlindTransfers,
    bool IsMuted,
    bool DoNotDisturb,
    int MissedWhileDoNotDisturb,
    WrapUpSnapshot? WrapUp,
    EffectiveAudioDevices AudioDevices)
{
    /// <summary>
    /// Whether the phone takes a new incoming call. Do-not-disturb wins over wrap-up, because it
    /// stays on when the wrap-up ends.
    /// </summary>
    public PhoneAvailability Availability =>
        DoNotDisturb ? PhoneAvailability.DoNotDisturb
        : WrapUp is not null ? PhoneAvailability.WrapUp
        : PhoneAvailability.Available;

    /// <summary>
    /// Compares by content, so two snapshots describing the same phone are equal.
    /// </summary>
    /// <remarks>
    /// Without this the collections compare by reference and no snapshot ever equals another, which
    /// would make "has anything actually changed?" unanswerable for a consumer deciding whether to
    /// redraw.
    /// </remarks>
    /// <param name="other">The snapshot to compare with.</param>
    /// <returns><see langword="true"/> when both describe the same phone.</returns>
    public bool Equals(PhoneSnapshot? other) =>
        other is not null
        && HostInstanceId == other.HostInstanceId
        && Sequence == other.Sequence
        && Timestamp == other.Timestamp
        && IsMuted == other.IsMuted
        && DoNotDisturb == other.DoNotDisturb
        && MissedWhileDoNotDisturb == other.MissedWhileDoNotDisturb
        && WrapUp == other.WrapUp
        && AudioDevices == other.AudioDevices
        && StructuralEquality.SequenceEquals(Registrations, other.Registrations)
        && StructuralEquality.SequenceEquals(Lines, other.Lines)
        && StructuralEquality.SequenceEquals(Calls, other.Calls)
        && StructuralEquality.SequenceEquals(AttendedTransfers, other.AttendedTransfers)
        && StructuralEquality.SequenceEquals(BlindTransfers, other.BlindTransfers);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var accumulator = new HashCode();

        accumulator.Add(HostInstanceId);
        accumulator.Add(Sequence);
        accumulator.Add(IsMuted);
        accumulator.Add(DoNotDisturb);
        accumulator.Add(MissedWhileDoNotDisturb);
        accumulator.Add(WrapUp);
        accumulator.Add(StructuralEquality.SequenceHashCode(Calls));
        accumulator.Add(StructuralEquality.SequenceHashCode(Lines));

        return accumulator.ToHashCode();
    }
}
