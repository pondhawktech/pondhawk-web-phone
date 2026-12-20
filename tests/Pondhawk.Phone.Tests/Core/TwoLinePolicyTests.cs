// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// The two-line policy, and the invariant that makes it safe.
/// </summary>
public sealed class TwoLinePolicyTests
{
    [Fact]
    public async Task Answering_a_second_call_holds_the_first_before_the_second_is_answered()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var first = await harness.AnswerAnInboundCallAsync("1111");

        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.State == CallState.Connected),
            "the second call should connect");

        harness.Call(first).HoldState.ShouldBe(HoldState.LocalHeld);
        harness.Call(first).OwnsLocalAudio.ShouldBeFalse();

        harness.Call(second).HoldState.ShouldBe(HoldState.None);
        harness.Call(second).OwnsLocalAudio.ShouldBeTrue();

        harness.AudioOwners().Count.ShouldBe(1);
        harness.Snapshot.Lines.First(l => l.Number == 1).State.ShouldBe(LineState.Held);
        harness.Snapshot.Lines.First(l => l.Number == 2).State.ShouldBe(LineState.Active);
    }

    [Fact]
    public async Task When_the_hold_fails_the_second_call_is_not_answered_and_the_first_is_retained()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var first = await harness.AnswerAnInboundCallAsync("1111");

        // Bridging a customer to a second caller is worse than missing
        // the second call, so a failed hold abandons the answer rather than proceeding.
        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.Hold, SimulatedFaultKind.Refuse, PhoneFailureReason.MediaFailure));

        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });

        // Wait for the notice rather than for the state. The loop emits the call change first and
        // the notice immediately after, so a state-based wait can resume between the two.
        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>();
        notice.Severity.ShouldBe(PhoneNoticeSeverity.Warning);
        notice.Failure!.Reason.ShouldBe(PhoneFailureReason.MediaFailure);

        harness.Call(first).State.ShouldBe(CallState.Connected);
        harness.Call(first).HoldState.ShouldBe(HoldState.None);
        harness.Call(first).OwnsLocalAudio.ShouldBeTrue();
        harness.Call(first).PendingOperation.ShouldBe(CallOperation.None);

        harness.Call(second).State.ShouldBe(CallState.IncomingRinging);
        harness.Call(second).OwnsLocalAudio.ShouldBeFalse();
    }

    [Fact]
    public async Task Switching_back_and_forth_ten_times_never_bridges_the_two_calls()
    {
        // Acceptance scenario B: the agent switches at least ten times with no audio bridge and no
        // state corruption. The harness verifies the audio invariant after every single event, so
        // a momentary double-ownership during any switch fails this test.
        await using var harness = await CoordinatorHarness.StartAsync();

        var first = await harness.AnswerAnInboundCallAsync("1111");
        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.OwnsLocalAudio),
            "the second call should take the audio");

        for (var round = 0; round < 10; round++)
        {
            var target = round % 2 == 0 ? first : second;
            var other = round % 2 == 0 ? second : first;

            await harness.SubmitAsync(new SwitchToCallCommand(target) { Id = CommandId.New() });

            await harness.WaitForAsync(
                s => s.Calls.Any(c => c.Id == target && c.OwnsLocalAudio && c.HoldState == HoldState.None),
                $"round {round}: the call switched to should take the audio");

            harness.Call(target).OwnsLocalAudio.ShouldBeTrue();
            harness.Call(other).OwnsLocalAudio.ShouldBeFalse();
            harness.Call(other).HoldState.ShouldBe(HoldState.LocalHeld);
            harness.AudioOwners().Count.ShouldBe(1, harness.Describe());
        }

        harness.ThrowIfInvariantViolated();
    }

    [Fact]
    public async Task A_third_call_is_refused_with_busy_and_the_calls_in_progress_are_undisturbed()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        var first = await harness.AnswerAnInboundCallAsync("1111");
        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.State == CallState.Connected),
            "the second call should connect");

        harness.Provider.InjectIncomingCall("3333");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.RemoteParty.Number == "3333" && c.IsTerminal),
            "the third call should be refused");

        var third = harness.Snapshot.Calls.First(c => c.RemoteParty.Number == "3333");

        // Not Rejected: the agent did not decline this, the phone had no room for it. A consumer
        // building history needs to tell those apart, because they say different things about the
        // agent and about the staffing.
        third.Disposition.ShouldBe(CallDisposition.RefusedBusy);
        third.LineNumber.ShouldBeNull();

        // Acceptance scenario F: the existing calls are unaffected.
        harness.Call(first).State.ShouldBe(CallState.Connected);
        harness.Call(first).HoldState.ShouldBe(HoldState.LocalHeld);
        harness.Call(second).State.ShouldBe(CallState.Connected);
        harness.Call(second).OwnsLocalAudio.ShouldBeTrue();
    }

    [Fact]
    public async Task A_terminal_call_still_on_display_does_not_block_a_new_one()
    {
        // Retention is long here on purpose: the new call must claim the
        // appearance immediately rather than waiting for the timer.
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromMinutes(5) },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);

        var first = await harness.AnswerAnInboundCallAsync("1111");
        var (second, secondProvider) = await harness.ReceiveCallAsync("2222");

        harness.Provider.RemoteHangUp(secondProvider);
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.IsTerminal),
            "the second call should end");

        harness.Snapshot.Lines.First(l => l.Number == 2).State.ShouldBe(LineState.Clearing);

        harness.Provider.InjectIncomingCall("4444");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.RemoteParty.Number == "4444" && c.LineNumber is not null),
            "the new call should claim the line the ended call was still occupying");

        var newCall = harness.Snapshot.Calls.First(c => c.RemoteParty.Number == "4444");
        newCall.LineNumber.ShouldBe(2);
        newCall.State.ShouldBe(CallState.IncomingRinging);

        harness.Call(first).State.ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task An_operation_the_provider_never_confirms_fails_on_the_runtimes_own_deadline()
    {
        var options = new CoordinatorOptions
        {
            Deadlines = new OperationDeadlines { Hold = TimeSpan.FromSeconds(5) },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);
        var call = await harness.AnswerAnInboundCallAsync("1111");

        // A stack that accepts and then wedges is more common than one that returns an error.
        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.Hold, SimulatedFaultKind.AcceptAndNeverConfirm));

        await harness.SubmitAsync(new HoldCallCommand(call) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.PendingOperation == CallOperation.Holding),
            "the hold should be reported as pending");

        await harness.AdvanceAsync(TimeSpan.FromSeconds(6));

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.PendingOperation == CallOperation.None),
            "the deadline should clear the pending operation");

        harness.Call(call).HoldState.ShouldBe(HoldState.None);
        harness.Call(call).State.ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task The_far_end_holding_us_is_reported_without_taking_the_local_devices_away()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        harness.Provider.RemoteHold(providerCall);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.HoldState.HasFlag(HoldState.RemoteHeld)),
            "remote hold should be reported");

        var held = harness.Call(call);
        held.HoldState.ShouldBe(HoldState.RemoteHeld);
        held.State.ShouldBe(CallState.Connected);
        held.IsAudible.ShouldBeFalse();

        // We did not hand the devices to anything else, so we still hold them.
        held.OwnsLocalAudio.ShouldBeTrue();

        harness.Provider.RemoteUnhold(providerCall);
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.HoldState == HoldState.None),
            "remote unhold should be reported");

        harness.Call(call).IsAudible.ShouldBeTrue();
    }

    [Fact]
    public async Task Both_endpoints_holding_at_once_is_representable()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        harness.Provider.RemoteHold(providerCall);
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.HoldState.HasFlag(HoldState.RemoteHeld)),
            "remote hold should be reported");

        await harness.SubmitAsync(new HoldCallCommand(call) { Id = CommandId.New() });

        // D-1: the both-held case falls out of the flags rather than needing its own name.
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.HoldState == (HoldState.LocalHeld | HoldState.RemoteHeld)),
            "both endpoints should be reported as holding");

        harness.Call(call).State.ShouldBe(CallState.Connected);
    }

    // ---------------------------------------------------------------------
    // Dialling a second call
    // ---------------------------------------------------------------------

    [Fact]
    public async Task Dialling_a_second_call_holds_the_first_before_placing_it()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var first = await harness.AnswerAnInboundCallAsync("1111");

        var (second, provider) = await harness.DialAsync("2002");
        harness.Provider.RemoteAnswer(provider);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.OwnsLocalAudio)
                 && s.Calls.Any(c => c.Id == first && c.HoldState.HasFlag(HoldState.LocalHeld) && !c.OwnsLocalAudio),
            "only the second call should have the microphone");

        // The order is the point. A call placed before the hold puts both callers on one microphone.
        var done = harness.Provider.History.Select(entry => entry.What).ToList();
        done.IndexOf("Hold").ShouldBeLessThan(done.IndexOf("MakeCall"));
    }

    [Fact]
    public async Task A_second_call_is_not_placed_when_the_first_cannot_be_held()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var first = await harness.AnswerAnInboundCallAsync("1111");
        harness.Provider.ArmFault(new SimulatedFault(SimulatedOperation.Hold, SimulatedFaultKind.Refuse));

        var result = await harness.SubmitAsync(
            new MakeCallCommand(new DialRequest("2002", AccountId.Primary)) { Id = CommandId.New() });
        var second = result.ShouldBeOfType<CommandResult<CallId>>().Value;

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.State == CallState.Failed), "the second call should fail");

        harness.Provider.History.ShouldNotContain(entry => entry.What == "MakeCall");
        harness.Call(first).OwnsLocalAudio.ShouldBeTrue("the first conversation goes on");
    }

    [Fact]
    public async Task When_two_dialled_calls_are_both_answered_the_later_one_is_held()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (first, firstProvider) = await harness.DialAsync("2001");
        var (second, secondProvider) = await harness.DialAsync("2002");

        harness.Provider.RemoteAnswer(firstProvider);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == first && c.OwnsLocalAudio), "the first should be live");
        harness.Provider.RemoteAnswer(secondProvider);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.HoldState.HasFlag(HoldState.LocalHeld) && !c.OwnsLocalAudio)
                 && s.Calls.Any(c => c.Id == first && c.HoldState == HoldState.None && c.OwnsLocalAudio),
            "only the first call should have the microphone");

        // And it is an ordinary held call: switching to it works and unmutes it.
        await harness.SubmitAsync(new SwitchToCallCommand(second) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.HoldState == HoldState.None && c.OwnsLocalAudio),
            "the second call should take over");
    }

    [Fact]
    public async Task A_second_answered_call_that_cannot_be_held_is_ended()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (first, firstProvider) = await harness.DialAsync("2001");
        var (second, secondProvider) = await harness.DialAsync("2002");
        harness.Provider.RemoteAnswer(firstProvider);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == first && c.OwnsLocalAudio), "the first should be live");

        harness.Provider.ArmFault(new SimulatedFault(SimulatedOperation.Hold, SimulatedFaultKind.Refuse));
        harness.Provider.RemoteAnswer(secondProvider);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.IsTerminal), "the second call should be ended");
        harness.Call(first).OwnsLocalAudio.ShouldBeTrue("the first conversation goes on");
    }

    [Fact]
    public async Task Dialling_while_a_hold_is_under_way_waits_for_it_and_does_not_ask_twice()
    {
        // A browser refuses to hold a call whose hold is still being negotiated.
        var delay = TimeSpan.FromSeconds(1);
        await using var harness = await CoordinatorHarness.StartAsync(
            simulation: new SimulationOptions { OperationDelay = delay });
        var (first, _) = await harness.ReceiveCallAsync("1111");
        await harness.SubmitAsync(new AnswerCallCommand(first) { Id = CommandId.New() });
        await harness.WaitForProviderAsync(
            () => harness.Provider.History.Any(e => e.What == "Answer"), "the answer should reach the provider");
        harness.Time.Advance(delay);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == first && c.OwnsLocalAudio), "the first should be live");

        await harness.SubmitAsync(new HoldCallCommand(first) { Id = CommandId.New() });
        await harness.SubmitAsync(
            new MakeCallCommand(new DialRequest("2002", AccountId.Primary)) { Id = CommandId.New() });
        await harness.WaitForProviderAsync(
            () => harness.Provider.History.Any(e => e.What == "Hold"), "the hold should reach the provider");
        harness.Provider.History.ShouldNotContain(e => e.What == "MakeCall", "the first is not held yet");

        harness.Time.Advance(delay);
        await harness.WaitForProviderAsync(
            () => harness.Provider.History.Any(e => e.What == "MakeCall"), "the second call should be placed");
        harness.Provider.History.Count(e => e.What == "Hold").ShouldBe(1);
    }
}
