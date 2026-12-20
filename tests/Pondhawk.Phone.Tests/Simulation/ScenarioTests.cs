// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Time.Testing;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Simulation.Tests;

/// <summary>
/// The scenario DSL: describing how the simulated world behaves rather than scripting what it does.
/// </summary>
public sealed class ScenarioTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_scenario_reads_as_prose_and_builds_what_it_says()
    {
        var scenario = PhoneScenario.Create("a normal call")
            .RegistrationSucceeds(after: TimeSpan.FromMilliseconds(100))
            .WhenDialed("1002")
                .Rings(after: TimeSpan.FromMilliseconds(200))
                .Connects(after: TimeSpan.FromMilliseconds(500))
            .WhenDialed("1003")
                .Fails(PhoneFailureReason.Busy)
            .IncomingCallFrom("5551234", at: TimeSpan.FromSeconds(2))
            .Build();

        scenario.Name.ShouldBe("a normal call");
        scenario.Registration.Succeeds.ShouldBeTrue();
        scenario.Registration.After.ShouldBe(TimeSpan.FromMilliseconds(100));

        var toExtension = scenario.RuleFor("1002").ShouldNotBeNull();
        toExtension.RingAfter.ShouldBe(TimeSpan.FromMilliseconds(200));
        toExtension.ConnectAfter.ShouldBe(TimeSpan.FromMilliseconds(500));

        scenario.RuleFor("1003")!.FailsWith.ShouldBe(PhoneFailureReason.Busy);
        scenario.Inbound.ShouldHaveSingleItem().From.ShouldBe("5551234");
    }

    [Fact]
    public void Describing_the_far_end_before_naming_a_destination_is_refused()
    {
        // Rather than quietly attaching the step to nothing, which is the kind of mistake that
        // makes a scenario silently not do what it reads as doing.
        Should.Throw<InvalidOperationException>(() =>
            PhoneScenario.Create().Connects(after: TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void An_exact_destination_wins_over_the_wildcard()
    {
        var scenario = PhoneScenario.Create()
            .WhenDialedAnywhereElse().Fails(PhoneFailureReason.NotFound)
            .WhenDialed("1002").Connects()
            .Build();

        scenario.RuleFor("1002")!.ConnectAfter.ShouldNotBeNull();
        scenario.RuleFor("9999")!.FailsWith.ShouldBe(PhoneFailureReason.NotFound);
    }

    [Fact]
    public async Task The_far_end_answers_on_the_scenario_schedule_and_not_before()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create("a normal call")
            .WhenDialed("1002")
                .Rings(after: TimeSpan.FromMilliseconds(200))
                .Connects(after: TimeSpan.FromMilliseconds(500))
            .Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        var placed = await provider.MakeCallAsync(AccountId.Primary, "1002", CallToken.New(), Ct);
        var callId = placed.Value;

        provider.StateOf(callId).ShouldBe(CallState.OutgoingDialing);

        time.Advance(TimeSpan.FromMilliseconds(200));
        provider.StateOf(callId).ShouldBe(CallState.OutgoingRinging);

        // Not yet: the scenario said five hundred milliseconds.
        time.Advance(TimeSpan.FromMilliseconds(299));
        provider.StateOf(callId).ShouldBe(CallState.OutgoingRinging);

        time.Advance(TimeSpan.FromMilliseconds(1));
        provider.StateOf(callId).ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task A_call_arrives_on_its_own_at_the_time_the_scenario_names()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create()
            .IncomingCallFrom("5551234", at: TimeSpan.FromSeconds(2))
            .Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        provider.KnownCalls.ShouldBeEmpty();

        time.Advance(TimeSpan.FromSeconds(2));

        var call = provider.KnownCalls.ShouldHaveSingleItem();
        provider.StateOf(call).ShouldBe(CallState.IncomingRinging);
    }

    [Fact]
    public async Task A_caller_who_gives_up_stops_ringing()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create()
            .IncomingCallFrom("5551234", at: TimeSpan.FromSeconds(1), abandonAfter: TimeSpan.FromSeconds(10))
            .Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        time.Advance(TimeSpan.FromSeconds(1));
        var call = provider.KnownCalls.ShouldHaveSingleItem();

        time.Advance(TimeSpan.FromSeconds(10));

        // An abandoned call is the one an agent notices missing, rather than one they answered.
        provider.StateOf(call).ShouldBe(CallState.Disconnected);
    }

    [Fact]
    public async Task Strict_mode_refuses_a_destination_nobody_described_and_records_it()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create("only 1002")
            .Strict()
            .WhenDialed("1002").Connects()
            .Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        var permitted = await provider.MakeCallAsync(AccountId.Primary, "1002", CallToken.New(), Ct);
        permitted.Accepted.ShouldBeTrue();

        var refused = await provider.MakeCallAsync(AccountId.Primary, "9999", CallToken.New(), Ct);

        refused.Accepted.ShouldBeFalse();
        refused.Failure!.Reason.ShouldBe(PhoneFailureReason.InvalidDestination);

        // The assertion worth making in a strict test: the runtime did exactly what the scenario
        // said and nothing else.
        provider.ScenarioViolations.ShouldHaveSingleItem().ShouldContain("9999");
    }

    [Fact]
    public async Task Permissive_mode_lets_an_undescribed_destination_behave_ordinarily()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create().WhenDialed("1002").Connects().Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        var placed = await provider.MakeCallAsync(AccountId.Primary, "9999", CallToken.New(), Ct);

        placed.Accepted.ShouldBeTrue();
        provider.ScenarioViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_scenario_can_refuse_a_registration()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));

        var scenario = PhoneScenario.Create()
            .RegistrationFails(PhoneFailureReason.Unauthorized, after: TimeSpan.FromSeconds(1))
            .Build();

        await using var provider = new SimulationPhoneProvider(new SimulationOptions { Scenario = scenario }, time);
        await provider.StartAsync(new ProviderStartOptions(), Ct);

        await provider.RegisterAsync(
            AccountId.Primary,
            new ProviderRegistrationOptions { UserName = "1001", Domain = "example.test", Password = "secret" },
            Ct);

        time.Advance(TimeSpan.FromSeconds(1));

        var events = await ReadAsync(provider);
        var registration = events.OfType<RegistrationStateChangedEvent>().Last();

        registration.State.ShouldBe(RegistrationState.Failed);
        registration.Failure!.Reason.ShouldBe(PhoneFailureReason.Unauthorized);
    }

    [Fact]
    public void A_scenario_survives_a_trip_through_JSON()
    {
        // The file format exists so a demo or a QA script is data rather than code, which is only
        // true if what comes back is what went in.
        var scenario = PhoneScenario.Create("a busy afternoon")
            .Strict()
            .RegistrationSucceeds(after: TimeSpan.FromMilliseconds(100))
            .WhenDialed("1002")
                .Rings(after: TimeSpan.FromMilliseconds(200))
                .Connects(after: TimeSpan.FromMilliseconds(500))
                .RemoteHangsUp(after: TimeSpan.FromMinutes(3))
            .WhenDialedAnywhereElse()
                .Fails(PhoneFailureReason.NotFound)
            .IncomingCallFrom("5551234", at: TimeSpan.FromSeconds(2), abandonAfter: TimeSpan.FromSeconds(20))
            .Build();

        var restored = PhoneScenarioFile.Parse(PhoneScenarioFile.Write(scenario));

        restored.ShouldBe(scenario);
    }

    [Fact]
    public void The_JSON_is_readable_by_somebody_who_is_not_a_developer()
    {
        var scenario = PhoneScenario.Create("a normal call")
            .WhenDialed("1002").Connects(after: TimeSpan.FromMilliseconds(500))
            .Build();

        var json = PhoneScenarioFile.Write(scenario);

        // Names, not numbers, and durations a person can read.
        json.ShouldContain("\"name\": \"a normal call\"");
        json.ShouldContain("\"destination\": \"1002\"");
        json.ShouldContain("00:00:00.5");
        json.ShouldNotContain("\"mode\": 0");
    }

    [Fact]
    public void A_malformed_scenario_file_says_what_is_wrong_with_it()
    {
        var thrown = Should.Throw<InvalidOperationException>(() =>
            PhoneScenarioFile.Parse("{ this is not json }"));

        thrown.Message.ShouldStartWith("The scenario could not be read");
    }

    private static async Task<IReadOnlyList<ProviderEvent>> ReadAsync(SimulationPhoneProvider provider)
    {
        var events = new List<ProviderEvent>();
        using var window = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        try
        {
            await foreach (var providerEvent in provider.ReadEventsAsync(window.Token))
            {
                events.Add(providerEvent);
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed; everything emitted so far has been collected.
        }

        return events;
    }
}
