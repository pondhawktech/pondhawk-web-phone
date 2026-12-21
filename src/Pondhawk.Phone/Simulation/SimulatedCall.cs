// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>The simulated stack's own view of a call.</summary>
internal sealed class SimulatedCall
{
    public required ProviderCallId Id { get; init; }

    public required AccountId AccountId { get; init; }

    public required RemoteParty RemoteParty { get; init; }

    public CallToken? Token { get; init; }

    public CallState State { get; set; } = CallState.Created;

    public HoldState HoldState { get; set; } = HoldState.None;

    public bool HasRecording { get; set; }

    public bool WasConnected { get; set; }

    public MuteDirections Muted { get; set; } = MuteDirections.None;

    // The whole request, not only the digit: a duration that never reaches the provider is
    // indistinguishable from one that does unless the far side records it.
    public List<DtmfRequest> DtmfSent { get; } = [];
}

/// <summary>What a history entry records.</summary>
internal enum SimulationHistoryKind
{
    /// <summary>The runtime asked the simulated stack to do something.</summary>
    Operation = 0,

    /// <summary>The simulated stack reported something.</summary>
    Event = 1,

    /// <summary>A test drove the far end or the environment.</summary>
    Control = 2
}

/// <summary>
/// One thing that happened, stamped with the simulated clock.
/// </summary>
/// <remarks>
/// Timestamps come from the injected <see cref="TimeProvider"/>, so under a manual clock the whole
/// history is reproducible — which is what makes it usable as evidence in a failing test rather
/// than just as a log.
/// </remarks>
/// <param name="Timestamp">When it happened, on the simulated clock.</param>
/// <param name="Kind">What sort of entry this is.</param>
/// <param name="What">The operation, event type or control action.</param>
/// <param name="CallId">The call concerned, when one was.</param>
/// <param name="Detail">Anything else worth recording.</param>
internal sealed record SimulationHistoryEntry(
    DateTimeOffset Timestamp,
    SimulationHistoryKind Kind,
    string What,
    string? CallId,
    string? Detail);
