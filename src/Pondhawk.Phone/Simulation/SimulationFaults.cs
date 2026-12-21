// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Simulation;

/// <summary>Which simulated operation a fault applies to.</summary>
internal enum SimulatedOperation
{
    /// <summary>Registration.</summary>
    Register = 0,

    /// <summary>Placing a call.</summary>
    MakeCall = 1,

    /// <summary>Answering a call.</summary>
    Answer = 2,

    /// <summary>Refusing a call.</summary>
    Reject = 3,

    /// <summary>Ending a call.</summary>
    HangUp = 4,

    /// <summary>Placing a call on hold.</summary>
    Hold = 5,

    /// <summary>Taking a call off hold.</summary>
    Resume = 6,

    /// <summary>Muting.</summary>
    Mute = 7,

    /// <summary>Sending DTMF.</summary>
    Dtmf = 8,

    /// <summary>Selecting audio devices.</summary>
    SelectDevices = 9,

    /// <summary>Transferring a call away without consulting the destination.</summary>
    BlindTransfer = 10,

    /// <summary>Connecting the original caller to the consultation party.</summary>
    AttendedTransfer = 11,

    /// <summary>Recording a call, or pausing the recording.</summary>
    Record = 12
}

/// <summary>What the simulated stack should do wrong.</summary>
internal enum SimulatedFaultKind
{
    /// <summary>Refuse the request outright.</summary>
    Refuse = 0,

    /// <summary>
    /// Accept the request and then never confirm it, so the runtime's own deadline has to fire.
    /// </summary>
    AcceptAndNeverConfirm = 1,

    /// <summary>Accept the request but take longer than usual to confirm it.</summary>
    Delay = 2,

    /// <summary>
    /// Accept the request and then report that it failed.
    /// </summary>
    /// <remarks>
    /// The shape a transfer fails in: the request was taken, and the far end then refused. Distinct
    /// from refusing outright, because by this point the runtime has already told the agent the
    /// transfer is under way.
    /// </remarks>
    AcceptThenFail = 3
}

/// <summary>One injected fault, armed for a number of occurrences.</summary>
/// <param name="Operation">Which operation it applies to.</param>
/// <param name="Kind">What goes wrong.</param>
/// <param name="Reason">The failure to report, when the fault refuses.</param>
/// <param name="Delay">How long to wait, when the fault delays.</param>
/// <param name="Occurrences">How many times it fires before disarming.</param>
internal sealed record SimulatedFault(
    SimulatedOperation Operation,
    SimulatedFaultKind Kind,
    PhoneFailureReason Reason = PhoneFailureReason.ProviderFault,
    TimeSpan Delay = default,
    int Occurrences = 1);
