// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// Do-not-disturb is enforced by the runtime, not by the PBX and not by the app.
/// </summary>
/// <remarks>
/// The phone is what answers the network, so it has to do the right thing with no user interface on screen at
/// all. The count is scoped to one do-not-disturb session and is the only thing the runtime keeps
/// — the refused calls themselves are reported as ordinary events for a consumer to record.
/// </remarks>
public sealed class DoNotDisturbTests
{
    [Fact]
    public async Task It_is_off_to_begin_with()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        harness.Snapshot.DoNotDisturb.ShouldBeFalse();
        harness.Snapshot.MissedWhileDoNotDisturb.ShouldBe(0);
    }

    [Fact]
    public async Task An_inbound_call_is_refused_while_it_is_on_and_never_takes_a_line()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        await harness.RegisterAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        harness.Provider.InjectIncomingCall("5551234");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.RemoteParty.Number == "5551234" && c.IsTerminal),
            "the call should be refused");

        var refused = harness.Snapshot.Calls.ShouldHaveSingleItem();
        refused.Disposition.ShouldBe(CallDisposition.RefusedDoNotDisturb);
        refused.LineNumber.ShouldBeNull();

        harness.Snapshot.Lines.ShouldAllBe(line => line.State == LineState.Idle);
    }

    [Fact]
    public async Task The_count_reports_how_many_have_been_turned_away_since_it_was_switched_on()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        foreach (var caller in new[] { "1111", "2222", "3333" })
        {
            harness.Provider.InjectIncomingCall(caller);
            await harness.WaitForAsync(
                s => s.Calls.Any(c => c.RemoteParty.Number == caller && c.IsTerminal),
                $"the call from {caller} should be refused");
        }

        harness.Snapshot.MissedWhileDoNotDisturb.ShouldBe(3);
    }

    [Fact]
    public async Task Switching_it_off_clears_the_count_but_not_the_history()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        harness.Provider.InjectIncomingCall("1111");
        harness.Provider.InjectIncomingCall("2222");

        await harness.WaitForAsync(s => s.MissedWhileDoNotDisturb == 2, "both calls should be counted");

        await harness.SubmitAsync(new SetDoNotDisturbCommand(false) { Id = CommandId.New() });
        await harness.WaitForAsync(s => !s.DoNotDisturb, "do not disturb should be off");

        harness.Snapshot.MissedWhileDoNotDisturb.ShouldBe(0);

        // The count is cleared; the calls are not. A consumer keeping history has already been
        // told about both, and can still be told again by replaying the stream.
        var refusals = harness.Events
            .OfType<CallEndedEvent>()
            .Where(e => e.Call.Disposition == CallDisposition.RefusedDoNotDisturb)
            .ToArray();

        refusals.Length.ShouldBe(2);
        refusals.Select(e => e.Call.RemoteParty.Number).ShouldBe(["1111", "2222"], ignoreOrder: true);
    }

    [Fact]
    public async Task Switching_it_on_again_starts_a_fresh_count()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        harness.Provider.InjectIncomingCall("1111");
        await harness.WaitForAsync(s => s.MissedWhileDoNotDisturb == 1, "the call should be counted");

        await harness.SubmitAsync(new SetDoNotDisturbCommand(false) { Id = CommandId.New() });
        await harness.WaitForAsync(s => !s.DoNotDisturb, "do not disturb should be off");

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on again");

        harness.Snapshot.MissedWhileDoNotDisturb.ShouldBe(0);
    }

    [Fact]
    public async Task A_call_already_in_progress_is_not_disturbed_by_switching_it_on()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        harness.Call(call).State.ShouldBe(CallState.Connected);
        harness.Call(call).OwnsLocalAudio.ShouldBeTrue();
    }

    [Fact]
    public async Task Outbound_dialling_still_works_while_it_is_on()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        await harness.RegisterAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        var (call, _) = await harness.DialAsync("2002");

        harness.Call(call).State.ShouldBe(CallState.OutgoingRinging);
        harness.Call(call).LineNumber.ShouldBe(1);
    }

    [Fact]
    public async Task It_takes_precedence_over_line_availability()
    {
        // Both lines are free, so nothing about capacity explains the refusal. The agent said not
        // to be interrupted, and that is the whole reason.
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        await harness.WaitForAsync(s => s.DoNotDisturb, "do not disturb should be on");

        harness.Provider.InjectIncomingCall("5551234");

        var ended = await harness.WaitForEventAsync<CallEndedEvent>();
        ended.Call.Disposition.ShouldBe(CallDisposition.RefusedDoNotDisturb);
        ended.Call.Disposition.ShouldNotBe(CallDisposition.RefusedBusy);
    }

    [Fact]
    public async Task The_count_is_reported_on_the_event_stream_so_a_consumer_need_not_poll()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.SubmitAsync(new SetDoNotDisturbCommand(true) { Id = CommandId.New() });
        harness.Provider.InjectIncomingCall("1111");

        var changed = await harness.WaitForEventAsync<DoNotDisturbChangedEvent>(e => e.MissedWhileEnabled == 1);

        changed.Enabled.ShouldBeTrue();
        changed.MissedWhileEnabled.ShouldBe(1);
    }

    [Fact]
    public async Task Setting_it_to_what_it_already_is_changes_nothing()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        var result = await harness.SubmitAsync(new SetDoNotDisturbCommand(false) { Id = CommandId.New() });

        result.IsAccepted.ShouldBeTrue();
        harness.Events.OfType<DoNotDisturbChangedEvent>().ShouldBeEmpty();
    }
}
