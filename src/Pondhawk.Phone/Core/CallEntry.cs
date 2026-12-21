// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// The coordinator's mutable view of one call.
/// </summary>
/// <remarks>
/// Mutable and unsynchronized because only the coordinator's loop ever touches it. It is projected
/// into an immutable <see cref="PhoneCallSnapshot"/> whenever state leaves the loop.
/// </remarks>
internal sealed class CallEntry
{
    public required CallId Id { get; init; }

    public required CallToken Token { get; init; }

    public required AccountId AccountId { get; init; }

    public required CallDirection Direction { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>
    /// The provider's identifier, absent until the provider names the call. An outbound call
    /// exists here before the provider has accepted it, which is why events are matched on
    /// <see cref="Token"/> as well.
    /// </summary>
    public ProviderCallId? ProviderCallId { get; set; }

    public int? LineNumber { get; set; }

    public CallState State { get; set; } = CallState.Created;

    public HoldState HoldState { get; set; } = HoldState.None;

    public CallOperation PendingOperation { get; set; } = CallOperation.None;

    public bool OwnsLocalAudio { get; set; }

    public RemoteParty RemoteParty { get; set; } = new(string.Empty, null, null);

    public DateTimeOffset? ConnectedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public CallDisposition Disposition { get; set; } = CallDisposition.None;

    public PhoneFailure? Failure { get; set; }

    public CallRecordingSnapshot Recording { get; set; } = new(null, RecordingState.Unavailable, false, false);

    /// <summary>Whether recording may still start by itself. It does so once, so a pause is respected.</summary>
    public bool MayStartRecording { get; set; } = true;

    public CallQuality? Quality { get; set; }

    /// <summary>Whether the call has reached a terminal state.</summary>
    public bool IsTerminal => CallStateMachine.IsTerminal(State);

    /// <summary>Whether audio would flow if this call owned the local devices.</summary>
    public bool IsAudible => State == CallState.Connected && HoldState == HoldState.None;

    /// <summary>Projects the current state into an immutable snapshot.</summary>
    /// <returns>The snapshot.</returns>
    public PhoneCallSnapshot ToSnapshot() => new(
        Id,
        AccountId,
        LineNumber,
        Direction,
        State,
        HoldState,
        PendingOperation,
        OwnsLocalAudio,
        RemoteParty,
        StartedAt,
        ConnectedAt,
        EndedAt,
        Disposition,
        Failure,
        Recording,
        Quality);
}
