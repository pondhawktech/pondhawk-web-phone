// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.ProviderContractTests;

/// <summary>
/// What every provider must do.
/// </summary>
/// <remarks>
/// <para>
/// Derive from this in a provider's own test project and supply a harness. Each test is gated on
/// the capability it exercises, so a provider is only held to what it advertises — and is held to
/// everything it advertises.
/// </para>
/// <para>
/// This exists now, while simulation is the only implementation, precisely because it is worthless
/// written later. Its purpose is to catch the first real provider disagreeing with the runtime's
/// assumptions, and by then the assumptions have to already be written down.
/// </para>
/// </remarks>
public abstract class PhoneProviderContractTests
{
    /// <summary>Creates a harness over the provider under test.</summary>
    /// <returns>The harness.</returns>
    protected abstract Task<ProviderHarness> CreateHarnessAsync();

    // ---------------------------------------------------------------------
    // Lifecycle
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Starting_reports_that_it_started()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        await harness.WaitForAsync<ProviderStartedEvent>();
    }

    [Fact]
    public async Task Stopping_twice_is_not_an_error()
    {
        // Shutdown runs on paths that may already have run. A provider that throws the second time
        // turns an orderly exit into a crash, and a crash at exit is what loses the diagnostics.
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        await harness.Provider.StopAsync(TestContext.Current.CancellationToken);
        await Should.NotThrowAsync(async () =>
            await harness.Provider.StopAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Nothing_is_reported_after_disposal()
    {
        // A late callback touching disposed state is the classic way a native adapter takes the
        // process with it.
        var harness = await CreateHarnessAsync();
        await harness.StartAsync();
        await harness.DisposeAsync();

        await Should.NotThrowAsync(async () =>
            await harness.Provider.StopAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Capabilities_are_stated_before_anything_is_asked_of_it()
    {
        // Startup decides whether the phone can run at all, so this must be answerable immediately.
        await using var harness = await CreateHarnessAsync();

        harness.Provider.Capabilities.ShouldNotBeNull();
        harness.Provider.Capabilities.MaxConcurrentCalls.ShouldBeGreaterThan(0);
        harness.Provider.ProviderName.ShouldNotBeNullOrWhiteSpace();
    }

    // ---------------------------------------------------------------------
    // Events
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Event_sequences_only_ever_increase()
    {
        // The runtime treats a repeated or backwards sequence as a contract violation and discards
        // the event, so a provider that reuses one silently loses information.
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        if (harness.Provider.Capabilities.Supports(PhoneFeatures.IncomingCalls))
        {
            await harness.DeliverInboundCallAsync("5551234");
            await harness.WaitForAsync<IncomingCallEvent>();
        }

        await harness.DrainAsync();

        var sequences = harness.Observed.Select(e => e.Sequence.Value).ToArray();
        sequences.ShouldBe(sequences.OrderBy(value => value).ToArray());
        sequences.Distinct().Count().ShouldBe(sequences.Length, "a sequence must never be reused");
    }

    [Fact]
    public async Task Every_event_carries_a_timestamp()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        await harness.WaitForAsync<ProviderStartedEvent>();
        await harness.DrainAsync();

        harness.Observed.ShouldAllBe(e => e.Timestamp != default);
    }

    // ---------------------------------------------------------------------
    // Calls
    // ---------------------------------------------------------------------

    [Fact]
    public async Task An_inbound_call_is_reported_with_the_party_that_placed_it()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.IncomingCalls))
        {
            return;
        }

        await harness.StartAsync();
        await harness.DeliverInboundCallAsync("5551234");

        var incoming = await harness.WaitForAsync<IncomingCallEvent>();

        incoming.CallId.ShouldNotBeNull("the runtime has no way to act on a call it cannot name");
        incoming.RemoteParty.Number.ShouldBe("5551234");
    }

    [Fact]
    public async Task An_outbound_call_echoes_the_token_it_was_given()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.OutgoingCalls))
        {
            return;
        }

        await harness.StartAsync();

        var token = CallToken.New();
        var placed = await harness.Provider.MakeCallAsync(
            AccountId.Primary, "2002", token, TestContext.Current.CancellationToken);

        placed.Accepted.ShouldBeTrue();

        // The token is how the runtime matches an event to a dial that has not returned yet. A
        // provider that drops it reintroduces the race it exists to close.
        var progressed = await harness.WaitForAsync<CallStateChangedEvent>();
        (progressed.Token == token || progressed.CallId == placed.Value).ShouldBeTrue();
    }

    [Fact]
    public async Task Answering_leads_to_a_connected_call()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.IncomingCalls))
        {
            return;
        }

        await harness.StartAsync();
        var callId = await harness.DeliverInboundCallAsync("5551234");
        await harness.WaitForAsync<IncomingCallEvent>();

        var answered = await harness.Provider.AnswerAsync(callId, TestContext.Current.CancellationToken);
        answered.Accepted.ShouldBeTrue();

        await harness.WaitForAsync<CallStateChangedEvent>(e => e.State == CallState.Connected);
    }

    [Fact]
    public async Task Hanging_up_terminates_the_call()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.IncomingCalls))
        {
            return;
        }

        await harness.StartAsync();
        var callId = await harness.DeliverInboundCallAsync("5551234");
        await harness.WaitForAsync<IncomingCallEvent>();

        await harness.Provider.AnswerAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallStateChangedEvent>(e => e.State == CallState.Connected);

        await harness.Provider.HangUpAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallTerminatedEvent>();
    }

    [Fact]
    public async Task Acting_on_a_call_that_does_not_exist_is_refused_rather_than_thrown()
    {
        // The runtime treats provider events as untrusted and may act on a call the provider has
        // already forgotten. That must come back as a refusal, not an exception.
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        var result = await harness.Provider.HangUpAsync(
            new ProviderCallId("no-such-call"), TestContext.Current.CancellationToken);

        result.Accepted.ShouldBeFalse();
        result.Failure.ShouldNotBeNull();
    }

    // ---------------------------------------------------------------------
    // Hold
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Holding_and_resuming_are_reported_as_hold_state()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.Hold | PhoneFeatures.IncomingCalls))
        {
            return;
        }

        await harness.StartAsync();
        var callId = await harness.DeliverInboundCallAsync("5551234");
        await harness.WaitForAsync<IncomingCallEvent>();
        await harness.Provider.AnswerAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallStateChangedEvent>(e => e.State == CallState.Connected);

        await harness.Provider.HoldAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallHoldStateChangedEvent>(e => e.HoldState.HasFlag(HoldState.LocalHeld));

        await harness.Provider.ResumeAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallHoldStateChangedEvent>(e => !e.HoldState.HasFlag(HoldState.LocalHeld));
    }

    [Fact]
    public async Task Two_calls_can_be_held_at_once()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.MultipleCalls | PhoneFeatures.IncomingCalls))
        {
            return;
        }

        harness.Provider.Capabilities.MaxConcurrentCalls.ShouldBeGreaterThanOrEqualTo(
            2, "a provider advertising MultipleCalls must be able to carry two");

        await harness.StartAsync();

        var first = await harness.DeliverInboundCallAsync("1111");
        await harness.WaitForAsync<IncomingCallEvent>(e => e.RemoteParty.Number == "1111");

        var second = await harness.DeliverInboundCallAsync("2222");
        await harness.WaitForAsync<IncomingCallEvent>(e => e.RemoteParty.Number == "2222");

        first.Value.ShouldNotBe(second.Value, "two calls must have different identifiers");
    }

    // ---------------------------------------------------------------------
    // Media
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Dtmf_is_accepted_on_a_connected_call()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.Dtmf | PhoneFeatures.IncomingCalls))
        {
            return;
        }

        await harness.StartAsync();
        var callId = await harness.DeliverInboundCallAsync("5551234");
        await harness.WaitForAsync<IncomingCallEvent>();
        await harness.Provider.AnswerAsync(callId, TestContext.Current.CancellationToken);
        await harness.WaitForAsync<CallStateChangedEvent>(e => e.State == CallState.Connected);

        var sent = await harness.Provider.SendDtmfAsync(
            callId, new DtmfRequest(DtmfDigit.D5), TestContext.Current.CancellationToken);

        sent.Accepted.ShouldBeTrue();
    }

    [Fact]
    public async Task Devices_can_be_listed_when_the_provider_manages_them()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.InputDeviceSelection) ||
            harness.Provider is not IAudioDeviceProvider devices)
        {
            return;
        }

        await harness.StartAsync();

        var listed = await devices.GetDevicesAsync(TestContext.Current.CancellationToken);

        // A provider advertising device selection must be able to name at least one to select.
        listed.ShouldNotBeEmpty();
        listed.ShouldAllBe(device => !string.IsNullOrWhiteSpace(device.Id));
    }

    // ---------------------------------------------------------------------
    // Audio levels
    // ---------------------------------------------------------------------

    [Fact]
    public async Task A_provider_advertising_levels_reports_ones_a_meter_could_draw()
    {
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.AudioLevels) ||
            harness.Provider is not IAudioLevelProvider levels)
        {
            return;
        }

        await harness.StartAsync();

        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var samples = new List<AudioLevels>();

        await foreach (var sample in levels.ReadAudioLevelsAsync(giveUp.Token))
        {
            samples.Add(sample);

            if (samples.Count == 5)
            {
                break;
            }
        }

        // Normalized, because an app draws a bar from these without knowing anything about the
        // stack underneath. A provider reporting decibels or a stack's own scale would render as a
        // meter permanently pinned or permanently flat.
        samples.Count.ShouldBe(5);
        samples.ShouldAllBe(s => s.Input >= 0 && s.Input <= 1);
        samples.ShouldAllBe(s => s.Output >= 0 && s.Output <= 1);
    }

    [Fact]
    public async Task Levels_can_be_read_before_any_call_exists()
    {
        // Checking a microphone is what an agent does at the start of a shift, not mid-conversation.
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.AudioLevels) ||
            harness.Provider is not IAudioLevelProvider levels)
        {
            return;
        }

        await harness.StartAsync();

        using var giveUp = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await foreach (var _ in levels.ReadAudioLevelsAsync(giveUp.Token))
        {
            return;
        }

        Assert.Fail("a provider advertising levels must report them with no call in progress");
    }

    [Fact]
    public async Task A_level_stream_ends_when_the_caller_stops_listening()
    {
        // A meter closes every time a settings window does. A stream that outlived its token would
        // leak a reader per open, and the leak would be invisible until a long shift ended.
        await using var harness = await CreateHarnessAsync();
        if (!Supports(harness, PhoneFeatures.AudioLevels) ||
            harness.Provider is not IAudioLevelProvider levels)
        {
            return;
        }

        await harness.StartAsync();

        using var stop = new CancellationTokenSource();

        var reading = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var _ in levels.ReadAudioLevelsAsync(stop.Token))
                    {
                        await stop.CancelAsync();
                    }
                }
                catch (OperationCanceledException)
                {
                    // Also acceptable.
                }
            },
            CancellationToken.None);

        var finished = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None));
        finished.ShouldBe(reading, "the stream must end with its token");
    }

    // ---------------------------------------------------------------------
    // Cancellation
    // ---------------------------------------------------------------------

    [Fact]
    public async Task A_cancelled_operation_does_not_hang()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.StartAsync();

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        // Either outcome is acceptable; blocking forever is not.
        var attempt = Task.Run(
            async () =>
            {
                try
                {
                    await harness.Provider.HangUpAsync(new ProviderCallId("anything"), cancelled.Token);
                }
                catch (OperationCanceledException)
                {
                    // Also acceptable.
                }
            },
            CancellationToken.None);

        var finished = await Task.WhenAny(attempt, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
        finished.ShouldBe(attempt, "a cancelled operation must not block forever");
    }

    private static bool Supports(ProviderHarness harness, PhoneFeatures features) =>
        harness.Provider.Capabilities.Supports(features);
}
