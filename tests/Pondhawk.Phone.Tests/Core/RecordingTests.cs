// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>The phone asks the PBX to record, and shows only what the PBX says is true.</summary>
public sealed class RecordingTests
{
    private const string Customer = "+18135550100";
    private static readonly RecordingPolicy ByAgent = new() { Enabled = true };
    private static readonly RecordingPolicy Incoming = new() { Enabled = true, StartsByItself = c => c.Direction == CallDirection.Incoming };

    [Fact]
    public async Task The_agent_starts_pauses_and_resumes_it()
    {
        await using var harness = await ReadyAsync(ByAgent);
        var call = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, call, RecordingState.Ready);
        harness.Call(call).Recording.Exists.ShouldBeFalse();

        await SetAsync(harness, call, true);
        await UntilAsync(harness, call, RecordingState.Recording);
        await SetAsync(harness, call, false);
        await UntilAsync(harness, call, RecordingState.Paused);
        await SetAsync(harness, call, true);
        await UntilAsync(harness, call, RecordingState.Recording);

        harness.Call(call).Recording.ShouldBe(new CallRecordingSnapshot("sim-1", RecordingState.Recording, IsPending: false, Exists: true));
    }

    [Fact]
    public async Task An_app_knows_the_id_while_the_call_still_rings()
    {
        await using var harness = await ReadyAsync(ByAgent);
        var (call, _) = await harness.ReceiveCallAsync(Customer);

        harness.Call(call).Recording.Id.ShouldBe("sim-1");
    }

    [Fact]
    public async Task Nothing_can_be_recorded_until_the_app_allows_it()
    {
        await using var harness = await ReadyAsync(new RecordingPolicy { StartsByItself = _ => true });
        var call = await harness.AnswerAnInboundCallAsync(Customer);

        (await SetAsync(harness, call, true)).IsAccepted.ShouldBeFalse();

        harness.Call(call).Recording.State.ShouldBe(RecordingState.Unavailable);
        harness.Provider.History.ShouldNotContain(entry => entry.What.StartsWith("Record(", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Before_the_PBX_is_ready_nothing_is_sent_because_it_would_act_as_a_key_press()
    {
        await using var harness = await ReadyAsync(ByAgent, recordsCalls: false);
        var call = await harness.AnswerAnInboundCallAsync(Customer);

        (await SetAsync(harness, call, true)).IsAccepted.ShouldBeFalse();

        harness.Provider.History.ShouldNotContain(entry => entry.What.StartsWith("Record(", StringComparison.Ordinal));
    }

    [Fact]
    public async Task It_starts_by_itself_only_on_the_calls_the_app_chose()
    {
        await using var harness = await ReadyAsync(Incoming);
        var incoming = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, incoming, RecordingState.Recording);

        var (outgoing, far) = await harness.DialAsync("5551234");
        harness.Provider.RemoteAnswer(far);
        await UntilAsync(harness, outgoing, RecordingState.Ready);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_starts_by_itself_whether_the_PBX_is_ready_before_or_after_the_call_connects(bool before)
    {
        await using var harness = await ReadyAsync(Incoming, recordsCalls: false);
        var (call, provider) = await harness.ReceiveCallAsync(Customer);

        if (before)
        {
            harness.Provider.ReportRecording(provider, RecordingState.Ready);
            await harness.WaitForAsync(s => s.Calls.Any(c => c.Recording.State == RecordingState.Ready), "the PBX should be ready");
            harness.Call(call).Recording.IsPending.ShouldBeFalse("the call is not connected yet");
        }

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });

        if (!before)
        {
            await harness.WaitForAsync(s => s.Calls.Any(c => c.State == CallState.Connected), "it should connect");
            harness.Provider.ReportRecording(provider, RecordingState.Ready);
        }

        await UntilAsync(harness, call, RecordingState.Recording);
    }

    [Fact]
    public async Task A_pause_is_respected_when_the_PBX_says_ready_again()
    {
        await using var harness = await ReadyAsync(Incoming);
        var call = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, call, RecordingState.Recording);
        await SetAsync(harness, call, false);
        await UntilAsync(harness, call, RecordingState.Paused);

        harness.Provider.ReportRecording(harness.Provider.KnownCalls[0], RecordingState.Ready);
        await UntilAsync(harness, call, RecordingState.Ready);

        harness.Call(call).Recording.IsPending.ShouldBeFalse();
    }

    [Fact]
    public async Task A_rule_of_the_app_that_fails_records_nothing_and_does_not_harm_the_call()
    {
        await using var harness = await ReadyAsync(
            new RecordingPolicy { Enabled = true, StartsByItself = _ => throw new InvalidOperationException("the app's bug") });
        var call = await harness.AnswerAnInboundCallAsync(Customer);

        await UntilAsync(harness, call, RecordingState.Ready);
        (await SetAsync(harness, call, true)).IsAccepted.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, PhoneNoticeSeverity.Warning, "may not be recorded")]
    [InlineData(false, PhoneNoticeSeverity.Error, "may still be recorded")]
    public async Task When_the_PBX_does_not_answer_the_phone_claims_nothing(bool on, PhoneNoticeSeverity severity, string says)
    {
        await using var harness = await ReadyAsync(ByAgent);
        var call = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, call, RecordingState.Ready);

        if (!on)
        {
            await SetAsync(harness, call, true);
            await UntilAsync(harness, call, RecordingState.Recording);
        }

        harness.Provider.ArmFault(new SimulatedFault(SimulatedOperation.Record, SimulatedFaultKind.AcceptAndNeverConfirm));
        await SetAsync(harness, call, on);
        harness.Call(call).Recording.IsPending.ShouldBeTrue();

        await harness.AdvanceAsync(TimeSpan.FromSeconds(2));

        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>();
        notice.Severity.ShouldBe(severity);
        notice.Message.ShouldContain(says);
        harness.Call(call).Recording.State.ShouldBe(RecordingState.Unknown);

        // The agent can ask again, and the answer settles it.
        await SetAsync(harness, call, false);
        await UntilAsync(harness, call, on ? RecordingState.Ready : RecordingState.Paused);
    }

    [Fact]
    public async Task A_pause_that_failed_says_that_the_call_is_still_recorded()
    {
        await using var harness = await ReadyAsync(Incoming);
        var call = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, call, RecordingState.Recording);
        harness.Provider.ArmFault(new SimulatedFault(SimulatedOperation.Record, SimulatedFaultKind.AcceptAndNeverConfirm));
        await SetAsync(harness, call, false);

        harness.Provider.ReportRecording(
            harness.Provider.KnownCalls[0], RecordingState.Recording, failure: PhoneFailure.Create(PhoneFailureReason.ProviderFault, "No."));

        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>();
        notice.Severity.ShouldBe(PhoneNoticeSeverity.Error);
        notice.Message.ShouldContain("still being recorded");
        harness.Call(call).Recording.ShouldBe(new CallRecordingSnapshot("sim-1", RecordingState.Recording, false, true));
    }

    [Fact]
    public async Task After_an_attended_transfer_the_call_gets_the_callers_id()
    {
        await using var harness = await ReadyAsync(ByAgent);
        var call = await harness.AnswerAnInboundCallAsync("101");
        await SetAsync(harness, call, true);
        await UntilAsync(harness, call, RecordingState.Recording);

        harness.Provider.ReportRecording(harness.Provider.KnownCalls[0], RecordingState.Ready, "the-caller");
        await UntilAsync(harness, call, RecordingState.Ready);

        harness.Call(call).Recording.ShouldBe(new CallRecordingSnapshot("the-caller", RecordingState.Ready, false, Exists: false));
    }

    [Fact]
    public async Task The_ended_call_still_says_that_a_recording_will_follow()
    {
        await using var harness = await ReadyAsync(Incoming);
        var call = await harness.AnswerAnInboundCallAsync(Customer);
        await UntilAsync(harness, call, RecordingState.Recording);

        await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });
        var ended = await harness.WaitForEventAsync<CallEndedEvent>();

        ended.Call.Recording.Id.ShouldBe("sim-1");
        ended.Call.Recording.Exists.ShouldBeTrue();
        (await SetAsync(harness, call, false)).IsAccepted.ShouldBeFalse();
    }

    private static async Task<CoordinatorHarness> ReadyAsync(RecordingPolicy policy, bool recordsCalls = true)
    {
        var harness = await CoordinatorHarness.StartAsync(
            new CoordinatorOptions { Recording = policy }, new SimulationOptions { RecordsCalls = recordsCalls });
        await harness.RegisterAsync();
        return harness;
    }

    private static Task<CommandResult> SetAsync(CoordinatorHarness harness, CallId call, bool on) =>
        harness.SubmitAsync(new SetRecordingCommand(call, on) { Id = CommandId.New() });

    private static Task UntilAsync(CoordinatorHarness harness, CallId call, RecordingState state) => harness.WaitForAsync(
        s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected && c.Recording.State == state && !c.Recording.IsPending),
        $"recording should be {state}");
}
