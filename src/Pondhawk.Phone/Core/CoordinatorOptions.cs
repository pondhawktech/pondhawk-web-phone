// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core;

/// <summary>
/// How long the runtime waits for a provider to confirm an operation before giving up on it.
/// </summary>
/// <remarks>
/// Every deadline in the system lives here. Providers are forbidden their own timeouts, because a
/// provider that gives up on its own schedule makes behaviour depend on wall-clock timing and puts
/// races beyond the reach of a deterministic test.
/// </remarks>
public sealed record OperationDeadlines
{
    /// <summary>How long to wait for a hold to be confirmed.</summary>
    public TimeSpan Hold { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for a resume to be confirmed.</summary>
    public TimeSpan Resume { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for an answer to be confirmed.</summary>
    public TimeSpan Answer { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait for a hang-up to be confirmed before forcing the call terminal.</summary>
    public TimeSpan HangUp { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long an outbound call may sit unnamed by the provider before it is failed.
    /// </summary>
    public TimeSpan Dial { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long to wait for a transfer to be confirmed.
    /// </summary>
    /// <remarks>
    /// Longer than the others because a transfer waits on a third party answering, and giving up
    /// early would abandon a customer mid-handover.
    /// </remarks>
    public TimeSpan Transfer { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>How the runtime refuses a call while do-not-disturb is on, or during wrap-up.</summary>
public sealed record DoNotDisturbPolicy
{
    /// <summary>
    /// How an inbound call is refused. Temporarily-unavailable is the conventional response and
    /// lets upstream routing treat the agent as away rather than engaged; deployments that prefer
    /// a busy indication can say so.
    /// </summary>
    public RejectReason RefuseWith { get; init; } = RejectReason.TemporarilyUnavailable;
}

/// <summary>The time an agent gets after an outside call, with no new calls.</summary>
public sealed record WrapUpPolicy
{
    /// <summary>How long it lasts. Zero switches wrap-up off.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How much time the agent gets by asking for more.</summary>
    public TimeSpan Extension { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The fewest digits an outside number has. A shorter number is an extension or a code such as
    /// <c>*43</c>, and starts no wrap-up. A caller who hides their number counts as outside.
    /// </summary>
    public int ShortestOutsideNumber { get; init; } = 7;
}

/// <summary>How the coordinator is configured.</summary>
public sealed record CoordinatorOptions
{
    /// <summary>Line allocation policy.</summary>
    public TwoLinePolicy Lines { get; init; } = new();

    /// <summary>Do-not-disturb policy.</summary>
    public DoNotDisturbPolicy DoNotDisturb { get; init; } = new();

    /// <summary>Wrap-up policy.</summary>
    public WrapUpPolicy WrapUp { get; init; } = new();

    /// <summary>Operation deadlines.</summary>
    public OperationDeadlines Deadlines { get; init; } = new();

    /// <summary>How many events the journal retains before a reconnecting client must re-hydrate.</summary>
    public int JournalCapacity { get; init; } = 2048;

    /// <summary>
    /// How many messages may queue for the coordinator's loop before the runtime considers itself
    /// overwhelmed.
    /// </summary>
    /// <remarks>
    /// Generous, because reaching it means a provider is flooding us or the loop has stalled —
    /// both of which are health events rather than ordinary backpressure.
    /// </remarks>
    public int MailboxCapacity { get; init; } = 4096;
}
