// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>The state of a blind transfer.</summary>
public enum BlindTransferState
{
    /// <summary>Accepted locally, not yet submitted to the provider.</summary>
    Requested = 0,

    /// <summary>Submitted; the provider has not reported an outcome.</summary>
    ProviderPending = 1,

    /// <summary>The far end is alerting. Reported only by providers that surface it.</summary>
    Ringing = 2,

    /// <summary>The transfer completed.</summary>
    Succeeded = 3,

    /// <summary>The transfer failed.</summary>
    Failed = 4,

    /// <summary>The runtime's deadline elapsed with no outcome.</summary>
    TimedOut = 5
}

/// <summary>The state of an attended-transfer workflow.</summary>
public enum AttendedTransferState
{
    /// <summary>The workflow has been created.</summary>
    Created = 0,

    /// <summary>The original call is being placed on hold.</summary>
    HoldingOriginal = 1,

    /// <summary>The consultation call is being placed.</summary>
    DialingConsultation = 2,

    /// <summary>The consultation destination is alerting.</summary>
    ConsultationRinging = 3,

    /// <summary>The agent is speaking with the consultation destination.</summary>
    ConsultationConnected = 4,

    /// <summary>Completion has been requested of the provider.</summary>
    Completing = 5,

    /// <summary>The transfer completed.</summary>
    Completed = 6,

    /// <summary>Cancellation has been requested.</summary>
    Cancelling = 7,

    /// <summary>The transfer was cancelled and the original call was recovered.</summary>
    Cancelled = 8,

    /// <summary>The consultation call has ended and the original call is being restored.</summary>
    RecoveringOriginal = 9,

    /// <summary>The workflow failed. Consult the failure, which may be <see cref="PhoneFailureReason.OriginalCallRecoveryFailed"/>.</summary>
    Failed = 10
}

/// <summary>A blind transfer in progress or recently completed.</summary>
/// <param name="CallId">The call being transferred away.</param>
/// <param name="Destination">Where it is being sent.</param>
/// <param name="State">The current state.</param>
/// <param name="Failure">The normalized failure, when the transfer did not succeed.</param>
public sealed record BlindTransferSnapshot(
    CallId CallId,
    string Destination,
    BlindTransferState State,
    PhoneFailure? Failure);

/// <summary>
/// An attended transfer, modelled as a first-class workflow rather than as a property of a call.
/// </summary>
/// <param name="Id">Identifies this workflow.</param>
/// <param name="OriginalCallId">The customer call being transferred away.</param>
/// <param name="ConsultationCallId">The consultation call, once it exists.</param>
/// <param name="Destination">Where the original call is being sent.</param>
/// <param name="State">The current state.</param>
/// <param name="Failure">The normalized failure, when the workflow did not succeed.</param>
public sealed record AttendedTransferSnapshot(
    TransferId Id,
    CallId OriginalCallId,
    CallId? ConsultationCallId,
    string Destination,
    AttendedTransferState State,
    PhoneFailure? Failure);
