// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// Describes a scenario in the order a person would say it out loud.
/// </summary>
/// <remarks>
/// <para>
/// The step methods apply to whichever destination was named last, so a scenario reads as prose:
/// </para>
/// <code>
/// var scenario = PhoneScenario.Create("a normal call")
///     .RegistrationSucceeds(after: TimeSpan.FromMilliseconds(100))
///     .WhenDialed("1002")
///         .Rings(after: TimeSpan.FromMilliseconds(200))
///         .Connects(after: TimeSpan.FromMilliseconds(500))
///     .WhenDialed("1003")
///         .Fails(PhoneFailureReason.Busy)
///     .IncomingCallFrom("5551234", at: TimeSpan.FromSeconds(2))
///     .Build();
/// </code>
/// <para>
/// Calling a step method before naming a destination is a mistake the builder refuses, rather than
/// quietly attaching it to nothing.
/// </para>
/// </remarks>
internal sealed class PhoneScenarioBuilder
{
    private readonly List<DialRule> _dial = [];
    private readonly List<InboundCallRule> _inbound = [];
    private readonly string _name;

    private ScenarioMode _mode = ScenarioMode.Permissive;
    private RegistrationRule _registration = new();
    private int _current = -1;

    internal PhoneScenarioBuilder(string name) => _name = name;

    /// <summary>Refuses anything this scenario does not describe.</summary>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder Strict()
    {
        _mode = ScenarioMode.Strict;
        return this;
    }

    /// <summary>Registration succeeds.</summary>
    /// <param name="after">How long it takes.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder RegistrationSucceeds(TimeSpan after = default)
    {
        _registration = new RegistrationRule(Succeeds: true, after);
        return this;
    }

    /// <summary>Registration fails.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="after">How long it takes to find out.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder RegistrationFails(
        PhoneFailureReason reason = PhoneFailureReason.Unauthorized,
        TimeSpan after = default)
    {
        _registration = new RegistrationRule(Succeeds: false, after, reason);
        return this;
    }

    /// <summary>Begins describing what happens when this destination is dialled.</summary>
    /// <param name="destination">The number. <c>*</c> matches anything not matched otherwise.</param>
    /// <returns>This builder, with subsequent steps applying to this destination.</returns>
    public PhoneScenarioBuilder WhenDialed(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        _dial.Add(new DialRule(destination));
        _current = _dial.Count - 1;
        return this;
    }

    /// <summary>Anything else dialled behaves this way.</summary>
    /// <returns>This builder, with subsequent steps applying to every other destination.</returns>
    public PhoneScenarioBuilder WhenDialedAnywhereElse() => WhenDialed("*");

    /// <summary>The far end starts alerting.</summary>
    /// <param name="after">When, measured from the moment the call was placed.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder Rings(TimeSpan after = default) =>
        Amend(rule => rule with { RingAfter = after });

    /// <summary>The far end answers.</summary>
    /// <param name="after">When, measured from the moment the call was placed.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder Connects(TimeSpan after = default) =>
        Amend(rule => rule with { ConnectAfter = after });

    /// <summary>The far end hangs up.</summary>
    /// <param name="after">When, measured from the moment the call was placed.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder RemoteHangsUp(TimeSpan after) =>
        Amend(rule => rule with { RemoteHangUpAfter = after });

    /// <summary>The call fails.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="after">When, measured from the moment the call was placed.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder Fails(PhoneFailureReason reason, TimeSpan after = default) =>
        Amend(rule => rule with { FailsWith = reason, FailsAfter = after });

    /// <summary>A call arrives on its own.</summary>
    /// <param name="from">Who is calling.</param>
    /// <param name="at">How long after the provider starts.</param>
    /// <param name="abandonAfter">How long the caller waits before giving up, if they do.</param>
    /// <returns>This builder.</returns>
    public PhoneScenarioBuilder IncomingCallFrom(string from, TimeSpan at, TimeSpan? abandonAfter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);

        _inbound.Add(new InboundCallRule(from, at, abandonAfter));

        // An inbound call is not a dial destination, so a following step method would be attaching
        // itself to whichever destination happened to be named earlier. Better to require a fresh
        // WhenDialed than to let that pass.
        _current = -1;
        return this;
    }

    /// <summary>Produces the scenario.</summary>
    /// <returns>The scenario.</returns>
    public PhoneScenario Build() => new()
    {
        Name = _name,
        Mode = _mode,
        Registration = _registration,
        Dial = [.. _dial],
        Inbound = [.. _inbound],
    };

    private PhoneScenarioBuilder Amend(Func<DialRule, DialRule> amend)
    {
        if (_current < 0)
        {
            throw new InvalidOperationException(
                "Name a destination with WhenDialed before describing what the far end does.");
        }

        _dial[_current] = amend(_dial[_current]);
        return this;
    }
}
