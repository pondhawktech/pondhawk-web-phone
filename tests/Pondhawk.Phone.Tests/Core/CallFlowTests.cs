// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>The ordinary flows, on a manual clock, with no real delays anywhere.</summary>
public sealed class CallFlowTests
{
    [Fact]
    public async Task Registering_reports_registered()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.RegisterAsync();

        var registration = harness.Snapshot.Registrations.ShouldHaveSingleItem();
        registration.State.ShouldBe(RegistrationState.Registered);
        registration.AccountId.ShouldBe(AccountId.Primary);
    }

    [Fact]
    public async Task A_registration_snapshot_never_carries_the_credential()
    {
        await using var harness = await CoordinatorHarness.StartAsync();

        await harness.RegisterAsync();

        // The credential submitted by RegisterAsync is "secret". It must not survive into anything
        // the phone publishes.
        var registration = harness.Snapshot.Registrations.ShouldHaveSingleItem();
        registration.Identity.ShouldNotContain("secret");
        registration.ToString().ShouldNotContain("secret");
    }

    [Fact]
    public async Task An_outbound_call_takes_line_one_and_connects_when_the_far_end_answers()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        await harness.RegisterAsync();

        var (callId, providerCallId) = await harness.DialAsync("2002");

        harness.Call(callId).LineNumber.ShouldBe(1);
        harness.Call(callId).Direction.ShouldBe(CallDirection.Outgoing);
        harness.Call(callId).RemoteParty.Number.ShouldBe("2002");

        harness.Provider.RemoteAnswer(providerCallId);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == callId && c.State == CallState.Connected),
            "the call should connect");

        var call = harness.Call(callId);
        call.OwnsLocalAudio.ShouldBeTrue();
        call.IsAudible.ShouldBeTrue();
        harness.AudioOwners().Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_inbound_call_rings_takes_a_line_and_connects_when_answered()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        await harness.RegisterAsync();

        harness.Provider.InjectIncomingCall("5551234");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.State == CallState.IncomingRinging),
            "the call should ring");

        var ringing = harness.Snapshot.Calls.ShouldHaveSingleItem();
        ringing.Direction.ShouldBe(CallDirection.Incoming);
        ringing.RemoteParty.Number.ShouldBe("5551234");
        ringing.LineNumber.ShouldBe(1);
        harness.Snapshot.Lines.First(l => l.Number == 1).State.ShouldBe(LineState.Ringing);

        await harness.SubmitAsync(new AnswerCallCommand(ringing.Id) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == ringing.Id && c.State == CallState.Connected),
            "the call should connect");

        harness.Call(ringing.Id).OwnsLocalAudio.ShouldBeTrue();
        harness.Snapshot.Lines.First(l => l.Number == 1).State.ShouldBe(LineState.Active);
    }

    [Fact]
    public async Task Hanging_up_ends_the_call_and_releases_local_audio()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");

        await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Disconnected),
            "the call should end");

        harness.Call(call).OwnsLocalAudio.ShouldBeFalse();
        harness.Call(call).Disposition.ShouldBe(CallDisposition.LocalHangUp);
        harness.AudioOwners().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_terminal_call_is_presented_briefly_and_then_cleared()
    {
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromSeconds(10) },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);
        var (call, providerCall) = await harness.ReceiveCallAsync("5551234");
        await harness.SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            "the call should connect");

        harness.Provider.RemoteHangUp(providerCall);

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Disconnected),
            "the call should end");

        // Still presented, so the agent can see how it ended.
        harness.Snapshot.Lines.First(l => l.Number == 1).State.ShouldBe(LineState.Clearing);

        await harness.AdvanceAsync(TimeSpan.FromSeconds(11));

        await harness.WaitForAsync(
            s => s.Calls.All(c => c.Id != call),
            "the call should be cleared from the display");

        harness.Snapshot.Lines.First(l => l.Number == 1).State.ShouldBe(LineState.Idle);
    }

    [Fact]
    public async Task Mute_is_a_property_of_the_phone_and_lands_on_the_call_holding_the_microphone()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        await harness.AnswerAnInboundCallAsync("5551234");

        await harness.SubmitAsync(new SetMuteCommand(true) { Id = CommandId.New() });

        await harness.WaitForAsync(s => s.IsMuted, "the phone should report itself muted");

        harness.Snapshot.IsMuted.ShouldBeTrue();
    }

    [Fact]
    public async Task Dtmf_reaches_the_provider_only_on_a_connected_call()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");

        var accepted = await harness.SubmitAsync(
            new SendDtmfCommand(call, DtmfDigit.D5) { Id = CommandId.New() });

        accepted.IsAccepted.ShouldBeTrue();

        await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.IsTerminal),
            "the call should end");

        var refused = await harness.SubmitAsync(
            new SendDtmfCommand(call, DtmfDigit.D5) { Id = CommandId.New() });

        refused.IsAccepted.ShouldBeFalse();
        refused.Failure!.Reason.ShouldBe(PhoneFailureReason.NotFound);
    }

    [Fact]
    public async Task A_dtmf_tone_with_no_duration_leaves_the_choice_to_the_provider()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");
        var providerCall = harness.Provider.FindByRemoteNumber("5551234")!.Value;

        (await harness.SubmitAsync(new SendDtmfCommand(call, DtmfDigit.D5) { Id = CommandId.New() }))
            .IsAccepted.ShouldBeTrue();

        await harness.WaitForProviderAsync(
            () => harness.Provider.DtmfRequestsOn(providerCall).Count == 1,
            "the digit should reach the provider");

        // Not DtmfTone.DefaultDuration: sending no duration and sending the conventional one are
        // different instructions, and the runtime must not turn the first into the second.
        harness.Provider.DtmfRequestsOn(providerCall).Single().Duration.ShouldBeNull();
    }

    [Fact]
    public async Task A_dtmf_tone_carries_the_duration_it_was_given()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");
        var providerCall = harness.Provider.FindByRemoteNumber("5551234")!.Value;

        var duration = TimeSpan.FromMilliseconds(250);

        (await harness.SubmitAsync(new SendDtmfCommand(call, DtmfDigit.D5, duration) { Id = CommandId.New() }))
            .IsAccepted.ShouldBeTrue();

        await harness.WaitForProviderAsync(
            () => harness.Provider.DtmfRequestsOn(providerCall).Count == 1,
            "the digit should reach the provider");

        harness.Provider.DtmfRequestsOn(providerCall).Single().Duration.ShouldBe(duration);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10)]
    [InlineData(30_000)]
    public async Task A_dtmf_tone_the_far_end_could_not_honour_is_refused(int milliseconds)
    {
        // A tone below the RFC 4733 floor is not reliably detected and one held for half a minute
        // is a stuck key, so neither reaches a native stack.
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("5551234");
        var providerCall = harness.Provider.FindByRemoteNumber("5551234")!.Value;

        var refused = await harness.SubmitAsync(
            new SendDtmfCommand(call, DtmfDigit.D5, TimeSpan.FromMilliseconds(milliseconds))
            {
                Id = CommandId.New(),
            });

        refused.IsAccepted.ShouldBeFalse();
        refused.Failure!.Reason.ShouldBe(PhoneFailureReason.Unsupported);
        harness.Provider.DtmfRequestsOn(providerCall).ShouldBeEmpty();
    }

    [Fact]
    public void The_accepted_duration_range_is_the_one_the_bounds_describe()
    {
        DtmfTone.IsValid(null).ShouldBeTrue("absent means the provider decides");
        DtmfTone.IsValid(DtmfTone.DefaultDuration).ShouldBeTrue();
        DtmfTone.IsValid(DtmfTone.MinimumDuration).ShouldBeTrue();
        DtmfTone.IsValid(DtmfTone.MaximumDuration).ShouldBeTrue();

        DtmfTone.IsValid(DtmfTone.MinimumDuration - TimeSpan.FromMilliseconds(1)).ShouldBeFalse();
        DtmfTone.IsValid(DtmfTone.MaximumDuration + TimeSpan.FromMilliseconds(1)).ShouldBeFalse();

        DtmfTone.DefaultDuration.ShouldBeInRange(DtmfTone.MinimumDuration, DtmfTone.MaximumDuration);
    }

    [Fact]
    public async Task A_confirmed_hold_or_resume_is_no_longer_reported_as_pending()
    {
        // A user interface disables its buttons while an operation is pending. If the snapshot kept
        // saying so after the confirmation, a held call could never be resumed from the screen.
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");

        await harness.SubmitAsync(new HoldCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c is { HoldState: HoldState.LocalHeld, PendingOperation: CallOperation.None }),
            "the hold should settle");

        await harness.SubmitAsync(new ResumeCallCommand(call) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c is { HoldState: HoldState.None, PendingOperation: CallOperation.None, OwnsLocalAudio: true }),
            "the resume should settle");
    }

    [Fact]
    public async Task Tones_and_mute_changes_reach_the_provider_in_the_order_they_were_asked_for()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");
        var asked = new List<string>();
        var accepted = new List<Task>();

        // Not awaited one by one: that would leave each time to finish before the next.
        for (var i = 0; i < 200; i++)
        {
            var digit = (DtmfDigit)(i % 10);
            asked.Add($"Dtmf({digit})");
            accepted.Add(harness.SubmitAsync(new SendDtmfCommand(call, digit) { Id = CommandId.New() }));
            accepted.Add(harness.SubmitAsync(new SetMuteCommand(i % 2 == 0) { Id = CommandId.New() }));
        }

        await Task.WhenAll(accepted);

        List<string> Told(string what) =>
            [.. harness.Provider.History.Select(e => e.What).Where(w => w.StartsWith(what, StringComparison.Ordinal))];

        // One more mute than the loop asked for: the first is applied when the call gets the microphone.
        await harness.WaitForProviderAsync(
            () => Told("Dtmf(").Count == 200 && Told("Mute(").Count == 201, "everything should be sent");

        Told("Dtmf(").ShouldBe(asked);
        Told("Mute(").Skip(1).ShouldBe(
            Enumerable.Range(0, 200).Select(i => i % 2 == 0 ? "Mute(Outgoing)" : "Mute(None)"));
    }
}
