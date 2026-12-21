// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Simulation;

/// <summary>How the simulated world treats something the scenario does not describe.</summary>
internal enum ScenarioMode
{
    /// <summary>Anything unspecified behaves sensibly by default.</summary>
    Permissive = 0,

    /// <summary>
    /// Anything unspecified is a violation: the operation is refused and recorded.
    /// </summary>
    /// <remarks>
    /// For a test that wants to assert the runtime did exactly these things and nothing else. A
    /// default that quietly succeeds hides the case where the runtime dialled somewhere nobody
    /// expected.
    /// </remarks>
    Strict = 1
}

/// <summary>What happens when the phone registers.</summary>
/// <param name="Succeeds">Whether registration succeeds.</param>
/// <param name="After">How long it takes.</param>
/// <param name="FailureReason">Why it fails, when it does.</param>
internal sealed record RegistrationRule(
    bool Succeeds = true,
    TimeSpan After = default,
    PhoneFailureReason FailureReason = PhoneFailureReason.Unauthorized);

/// <summary>What the far end does when this destination is dialled.</summary>
/// <remarks>
/// Times are measured from the moment the call is placed, on the injected clock — so under a
/// manual clock a test advances to exactly the instant it cares about.
/// </remarks>
/// <param name="Destination">The number dialled. <c>*</c> matches anything not matched otherwise.</param>
/// <param name="RingAfter">When the far end starts alerting.</param>
/// <param name="ConnectAfter">When the far end answers.</param>
/// <param name="RemoteHangUpAfter">When the far end hangs up, if it does.</param>
/// <param name="FailsWith">Why the call fails, if it does.</param>
/// <param name="FailsAfter">When the call fails.</param>
internal sealed record DialRule(
    string Destination,
    TimeSpan? RingAfter = null,
    TimeSpan? ConnectAfter = null,
    TimeSpan? RemoteHangUpAfter = null,
    PhoneFailureReason? FailsWith = null,
    TimeSpan FailsAfter = default);

/// <summary>A call that arrives on its own.</summary>
/// <param name="From">Who is calling.</param>
/// <param name="At">How long after the provider starts the call arrives.</param>
/// <param name="AbandonAfter">How long the caller waits before giving up, if they do.</param>
internal sealed record InboundCallRule(
    string From,
    TimeSpan At,
    TimeSpan? AbandonAfter = null);

/// <summary>
/// A description of how the simulated world behaves, rather than a script of what it does.
/// </summary>
/// <remarks>
/// <para>
/// The interactive controls say "make this happen now". A scenario says "this is how the far end
/// responds", and the provider then reacts on its own. The routine belongs here; the awkward
/// moment a test cares about still belongs in an interactive control.
/// </para>
/// <para>
/// Serializable, so a demo or a QA script is data rather than code.
/// </para>
/// </remarks>
internal sealed record PhoneScenario
{
    /// <summary>A name, for diagnostics and for whoever has to read the file.</summary>
    public string Name { get; init; } = "unnamed";

    /// <summary>How the world treats anything this scenario does not describe.</summary>
    public ScenarioMode Mode { get; init; } = ScenarioMode.Permissive;

    /// <summary>What happens when the phone registers.</summary>
    public RegistrationRule Registration { get; init; } = new();

    /// <summary>What the far end does for each destination.</summary>
    public IReadOnlyList<DialRule> Dial { get; init; } = [];

    /// <summary>Calls that arrive on their own.</summary>
    public IReadOnlyList<InboundCallRule> Inbound { get; init; } = [];

    /// <summary>Begins describing a scenario.</summary>
    /// <param name="name">A name for it.</param>
    /// <returns>A builder.</returns>
    public static PhoneScenarioBuilder Create(string name = "unnamed") => new(name);

    /// <summary>Compares by content, so a scenario read from a file equals the one written.</summary>
    /// <param name="other">The scenario to compare with.</param>
    /// <returns><see langword="true"/> when both describe the same world.</returns>
    public bool Equals(PhoneScenario? other) =>
        other is not null
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && Mode == other.Mode
        && Registration == other.Registration
        && StructuralEquality.SequenceEquals(Dial, other.Dial)
        && StructuralEquality.SequenceEquals(Inbound, other.Inbound);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(
        Name,
        Mode,
        Registration,
        StructuralEquality.SequenceHashCode(Dial),
        StructuralEquality.SequenceHashCode(Inbound));

    /// <summary>Finds the rule for a destination, preferring an exact match over the wildcard.</summary>
    /// <param name="destination">The number dialled.</param>
    /// <returns>The matching rule, or <see langword="null"/> when nothing matches.</returns>
    public DialRule? RuleFor(string destination) =>
        Dial.FirstOrDefault(rule => string.Equals(rule.Destination, destination, StringComparison.Ordinal))
        ?? Dial.FirstOrDefault(rule => rule.Destination == "*");
}
