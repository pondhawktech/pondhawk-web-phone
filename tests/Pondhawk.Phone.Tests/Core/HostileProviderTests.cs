// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// Provider events are untrusted input.
/// </summary>
/// <remarks>
/// Every test here makes the simulated stack break its own contract. A real stack under load,
/// mid-failure, or simply buggy does all of this, and the consequence of applying it is not an
/// untidy log — it is a line cleared while a customer is still on it.
/// </remarks>
public sealed class HostileProviderTests
{
    [Fact]
    public async Task A_repeated_event_is_discarded_rather_than_applied_twice()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        harness.Provider.RemoteHangUp(providerCall);

        // Waiting on the event rather than the state, because that is what is counted below. A
        // state-based wait can resume between the snapshot that shows the call terminal and the
        // notice that says so, and the count would then start from before the first one.
        await harness.WaitForEventAsync<CallEndedEvent>();

        var endedBefore = harness.Events.OfType<CallEndedEvent>().Count();

        harness.Provider.EmitDuplicateOfLastEvent();
        harness.Provider.EmitDuplicateOfLastEvent();

        // A barrier: anything already queued has been processed by the time this returns.
        await harness.SubmitAsync(new SetMuteCommand(false) { Id = CommandId.New() });

        harness.Events.OfType<CallEndedEvent>().Count().ShouldBe(endedBefore);
        harness.Call(call).Disposition.ShouldBe(CallDisposition.RemoteHangUp);
    }

    [Fact]
    public async Task An_event_stamped_with_a_sequence_already_passed_is_discarded()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        // Arrives late, claiming the call ended long ago.
        harness.Provider.EmitStaleEvent(
            new CallTerminatedEvent(CallDisposition.RemoteHangUp, null) { CallId = providerCall },
            sequence: 1);

        await harness.SubmitAsync(new SetMuteCommand(false) { Id = CommandId.New() });

        harness.Call(call).State.ShouldBe(CallState.Connected);
        harness.Call(call).IsTerminal.ShouldBeFalse();
    }

    [Fact]
    public async Task A_transition_the_state_machine_forbids_is_discarded()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        // A connected call cannot start ringing again.
        harness.Provider.EmitUnsolicited(
            new CallStateChangedEvent(CallState.IncomingRinging, null) { CallId = providerCall });

        await harness.SubmitAsync(new SetMuteCommand(false) { Id = CommandId.New() });

        harness.Call(call).State.ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task An_event_for_a_call_the_runtime_has_never_heard_of_is_discarded()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");

        harness.Provider.EmitUnsolicited(
            new CallTerminatedEvent(CallDisposition.RemoteHangUp, null)
            {
                CallId = new ProviderCallId("a-call-that-does-not-exist"),
            });

        await harness.SubmitAsync(new SetMuteCommand(false) { Id = CommandId.New() });

        harness.Call(call).State.ShouldBe(CallState.Connected);
        harness.Snapshot.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_forward_jump_in_the_provider_sequence_is_survived()
    {
        // A gap means the adapter dropped events under backpressure instead of blocking the
        // stack's thread — the behaviour the contract asks for. The runtime records it and carries
        // on rather than stalling.
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, providerCall) = await harness.ReceiveCallAsync("1111");

        harness.Provider.EmitStaleEvent(
            new CallStateChangedEvent(CallState.Connecting, null) { CallId = providerCall },
            sequence: 10_000);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connecting),
            "the event after the gap should still be applied");

        harness.Call(call).State.ShouldBe(CallState.Connecting);
    }

    [Fact]
    public async Task Nothing_is_raised_after_the_provider_is_disposed()
    {
        var harness = await CoordinatorHarness.StartAsync();
        var (_, providerCall) = await harness.ReceiveCallAsync("1111");

        await harness.DisposeAsync();

        // A late callback after teardown is the classic way a native adapter takes the process
        // with it. Emitting here must be inert.
        harness.Provider.EmitUnsolicited(
            new CallTerminatedEvent(CallDisposition.RemoteHangUp, null) { CallId = providerCall });

        Should.NotThrow(() => harness.Provider.EmitDuplicateOfLastEvent());
    }
}
