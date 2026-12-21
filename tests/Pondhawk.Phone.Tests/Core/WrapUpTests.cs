// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Core.Tests;

/// <summary>After an outside call the agent gets time to finish its work, and new calls are refused.</summary>
public sealed class WrapUpTests
{
    private const string Customer = "+18135550100";
    private static readonly TimeSpan Minute = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData(Customer, true)]
    [InlineData("5551234", true)]
    [InlineData("anonymous", true)]
    [InlineData("101", false)]
    [InlineData("*43", false)]
    public async Task It_starts_after_an_answered_outside_call_only(string from, bool starts)
    {
        await using var harness = await ReadyAsync();
        var call = await harness.AnswerAnInboundCallAsync(from);

        harness.Snapshot.WrapUp.ShouldBeNull("the call goes on");
        await EndAsync(harness, call);

        harness.Snapshot.WrapUp.ShouldBe(starts ? new WrapUpSnapshot(call, harness.Time.GetUtcNow() + Minute) : null);
        harness.Snapshot.Availability.ShouldBe(starts ? PhoneAvailability.WrapUp : PhoneAvailability.Available);
    }

    [Fact]
    public async Task It_starts_after_an_outgoing_call_that_was_answered_but_not_after_one_that_was_not()
    {
        await using var harness = await ReadyAsync();
        var (unanswered, _) = await harness.DialAsync(Customer);
        await EndAsync(harness, unanswered);
        harness.Snapshot.WrapUp.ShouldBeNull();

        var (answered, far) = await harness.DialAsync(Customer);
        harness.Provider.RemoteAnswer(far);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == answered && c.State == CallState.Connected), "it should connect");
        await EndAsync(harness, answered);

        harness.Snapshot.WrapUp?.CallId.ShouldBe(answered);
    }

    [Fact]
    public async Task A_call_that_comes_in_is_refused_without_a_line_and_one_after_it_rings()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));

        harness.Provider.InjectIncomingCall("5551234");
        var refused = await harness.WaitForEventAsync<CallEndedEvent>(e => e.Call.RemoteParty.Number == "5551234");

        refused.Call.Disposition.ShouldBe(CallDisposition.RefusedWrapUp);
        refused.Call.LineNumber.ShouldBeNull();
        harness.Snapshot.MissedWhileDoNotDisturb.ShouldBe(0);
        await harness.WaitForAsync(s => s.WrapUp?.Refused == 1, "the agent sees that a caller waited");

        await harness.AdvanceAsync(Minute);
        await harness.WaitForAsync(s => s.Availability == PhoneAvailability.Available, "the time should run out");
        await harness.ReceiveCallAsync("5551234");
    }

    [Fact]
    public async Task It_ends_when_the_agent_is_done()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));

        (await harness.SubmitAsync(new EndWrapUpCommand { Id = CommandId.New() })).IsAccepted.ShouldBeTrue();

        harness.Snapshot.WrapUp.ShouldBeNull();
        harness.Events.OfType<WrapUpChangedEvent>().Count().ShouldBe(2);
        (await harness.SubmitAsync(new EndWrapUpCommand { Id = CommandId.New() })).IsAccepted.ShouldBeTrue("it may just have run out");
        (await harness.SubmitAsync(new ExtendWrapUpCommand { Id = CommandId.New() })).IsAccepted.ShouldBeFalse();
    }

    [Fact]
    public async Task More_time_is_added_and_the_first_timer_no_longer_counts()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));
        await harness.SubmitAsync(new ExtendWrapUpCommand { Id = CommandId.New() });

        await harness.AdvanceAsync(Minute + TimeSpan.FromSeconds(59));
        harness.Snapshot.WrapUp.ShouldNotBeNull();

        await harness.AdvanceAsync(TimeSpan.FromSeconds(1));
        await harness.WaitForAsync(s => s.WrapUp is null, "the longer time should run out");
    }

    [Fact]
    public async Task A_timer_left_from_one_wrap_up_does_not_end_the_next()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(30));
        await harness.SubmitAsync(new EndWrapUpCommand { Id = CommandId.New() });
        var second = await harness.AnswerAnInboundCallAsync("5551234");
        await EndAsync(harness, second);

        await harness.AdvanceAsync(TimeSpan.FromSeconds(45));

        harness.Snapshot.WrapUp?.CallId.ShouldBe(second);
    }

    [Fact]
    public async Task It_waits_until_the_other_call_is_over_too()
    {
        await using var harness = await ReadyAsync();
        var customer = await harness.AnswerAnInboundCallAsync(Customer);
        var colleague = await harness.AnswerAnInboundCallAsync("101");

        await EndAsync(harness, customer);
        harness.Snapshot.WrapUp.ShouldBeNull("the agent still talks to a colleague");

        await EndAsync(harness, colleague);
        harness.Snapshot.WrapUp?.CallId.ShouldBe(customer);
    }

    [Fact]
    public async Task It_starts_once_after_an_attended_transfer()
    {
        await using var harness = await ReadyAsync();
        var (transfer, customer, _) = await harness.BeginConsultationAsync(Customer, "101");

        await harness.SubmitAsync(new CompleteAttendedTransferCommand(transfer) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.WrapUp is not null && s.Calls.All(c => c.IsTerminal), "wrap-up should start");

        harness.Snapshot.WrapUp?.CallId.ShouldBe(customer);
        harness.Events.OfType<WrapUpChangedEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_call_made_meanwhile_is_allowed_and_does_not_shorten_it()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));
        await harness.SubmitAsync(new ExtendWrapUpCommand { Id = CommandId.New() });
        var endsAt = harness.Snapshot.WrapUp!.EndsAt;

        var (back, far) = await harness.DialAsync(Customer);
        harness.Provider.RemoteAnswer(far);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == back && c.State == CallState.Connected), "it should connect");
        await EndAsync(harness, back);

        harness.Snapshot.WrapUp.ShouldBe(new WrapUpSnapshot(back, endsAt));
    }

    [Fact]
    public async Task Do_not_disturb_wins_and_stays_on_after_it()
    {
        await using var harness = await ReadyAsync();
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));
        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        harness.Snapshot.Availability.ShouldBe(PhoneAvailability.DoNotDisturb);

        await harness.AdvanceAsync(Minute);
        await harness.WaitForAsync(s => s.WrapUp is null, "the time should run out");

        harness.Snapshot.Availability.ShouldBe(PhoneAvailability.DoNotDisturb);
    }

    [Fact]
    public async Task An_app_can_switch_it_off()
    {
        await using var harness = await ReadyAsync(new CoordinatorOptions { WrapUp = new WrapUpPolicy { Duration = TimeSpan.Zero } });
        await EndAsync(harness, await harness.AnswerAnInboundCallAsync(Customer));

        harness.Snapshot.WrapUp.ShouldBeNull();
    }

    private static async Task<CoordinatorHarness> ReadyAsync(CoordinatorOptions? options = null)
    {
        var harness = await CoordinatorHarness.StartAsync(options);
        await harness.RegisterAsync();
        return harness;
    }

    private static async Task EndAsync(CoordinatorHarness harness, CallId call)
    {
        await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.Calls.All(c => c.Id != call || c.IsTerminal), "the call should end");

        // Ending a call emits several events. This command is handled after all of them.
        await harness.SubmitAsync(new SetMuteCommand(harness.Snapshot.IsMuted) { Id = CommandId.New() });
    }
}
