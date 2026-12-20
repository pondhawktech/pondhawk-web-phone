// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// Transfer workflows.
/// </summary>
/// <remarks>
/// The rule underneath every one of these: there is a customer on the original call, and nothing
/// may silently drop them.
/// </remarks>
public sealed class TransferTests
{
    // ---------------------------------------------------------------------
    // Blind transfer
    // ---------------------------------------------------------------------

    [Fact]
    public async Task A_blind_transfer_succeeds_and_the_call_leaves_with_a_transferred_disposition()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");

        await harness.SubmitAsync(new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.BlindTransfers.Any(t => t.CallId == call && t.State == BlindTransferState.Succeeded),
            "the transfer should succeed");

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.IsTerminal),
            "the call should leave this phone");

        harness.Call(call).Disposition.ShouldBe(CallDisposition.BlindTransferred);
        harness.Snapshot.BlindTransfers.ShouldHaveSingleItem().Destination.ShouldBe("3003");
    }

    [Fact]
    public async Task A_refused_blind_transfer_leaves_the_agent_still_talking_to_the_customer()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");

        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.BlindTransfer, SimulatedFaultKind.Refuse, PhoneFailureReason.NotFound));

        await harness.SubmitAsync(new BlindTransferCommand(call, "9999") { Id = CommandId.New() });

        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>();
        notice.Severity.ShouldBe(PhoneNoticeSeverity.Warning);

        // The only acceptable outcome of a failed transfer.
        harness.Call(call).State.ShouldBe(CallState.Connected);
        harness.Call(call).OwnsLocalAudio.ShouldBeTrue();
        harness.Snapshot.BlindTransfers.ShouldHaveSingleItem().State.ShouldBe(BlindTransferState.Failed);
    }

    [Fact]
    public async Task A_transfer_the_far_end_accepts_and_then_rejects_is_reported_as_failed()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var call = await harness.AnswerAnInboundCallAsync("1111");

        // The referral was taken and the destination then refused — by which point the agent has
        // already been told the transfer is under way.
        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.BlindTransfer,
            SimulatedFaultKind.AcceptThenFail,
            PhoneFailureReason.Busy));

        await harness.SubmitAsync(new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.BlindTransfers.Any(t => t.State == BlindTransferState.Failed),
            "the transfer should be reported as failed");

        harness.Snapshot.BlindTransfers.ShouldHaveSingleItem().Failure!.Reason.ShouldBe(PhoneFailureReason.Busy);
        harness.Call(call).State.ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task A_transfer_nobody_ever_confirms_ends_on_the_runtimes_own_deadline()
    {
        var options = new CoordinatorOptions
        {
            Deadlines = new OperationDeadlines { Transfer = TimeSpan.FromSeconds(30) },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);
        var call = await harness.AnswerAnInboundCallAsync("1111");

        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.BlindTransfer, SimulatedFaultKind.AcceptAndNeverConfirm));

        await harness.SubmitAsync(new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.BlindTransfers.Any(t => t.State == BlindTransferState.ProviderPending),
            "the transfer should be pending");

        await harness.AdvanceAsync(TimeSpan.FromSeconds(31));

        await harness.WaitForAsync(
            s => s.BlindTransfers.Any(t => t.State == BlindTransferState.Failed),
            "the deadline should end it");

        harness.Call(call).State.ShouldBe(CallState.Connected);
    }

    [Fact]
    public async Task Transferring_a_call_that_is_not_connected_is_refused()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (call, _) = await harness.ReceiveCallAsync("1111");

        var result = await harness.SubmitAsync(
            new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.InvalidState);
    }

    // ---------------------------------------------------------------------
    // Attended transfer
    // ---------------------------------------------------------------------

    [Fact]
    public async Task An_attended_transfer_holds_the_customer_and_consults_on_the_other_line()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var customer = await harness.AnswerAnInboundCallAsync("1111");

        var result = await harness.SubmitAsync(
            new BeginAttendedTransferCommand(customer, "3003") { Id = CommandId.New() });

        var transferId = result.ShouldBeOfType<CommandResult<TransferId>>().Value;

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t =>
                t.Id == transferId && t.State == AttendedTransferState.DialingConsultation),
            "the consultation should be dialled");

        // The customer is held before anyone else is dialled.
        harness.Call(customer).HoldState.ShouldBe(HoldState.LocalHeld);
        harness.Call(customer).OwnsLocalAudio.ShouldBeFalse();

        var transfer = harness.Snapshot.AttendedTransfers.ShouldHaveSingleItem();
        var consultation = harness.Call(transfer.ConsultationCallId!.Value);

        consultation.RemoteParty.Number.ShouldBe("3003");
        consultation.LineNumber.ShouldBe(2);
        consultation.Direction.ShouldBe(CallDirection.Outgoing);
    }

    [Fact]
    public async Task Completing_an_attended_transfer_clears_both_appearances()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        await harness.SubmitAsync(
            new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        // The workflow completing and the two calls clearing arrive as separate events, so the
        // predicate has to contain everything the assertions check.
        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.State == AttendedTransferState.Completed)
                 && s.Calls.Any(c => c.Id == customer && c.Disposition == CallDisposition.AttendedTransferred)
                 && s.Calls.Any(c => c.Id == consultation && c.Disposition == CallDisposition.AttendedTransferred)
                 && s.Calls.All(c => !c.OwnsLocalAudio),
            "the transfer should complete and both appearances should clear");

        // Acceptance scenario D steps 7 and 8.
        harness.Call(customer).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
    }

    [Fact]
    public async Task Completing_before_the_destination_answers_is_refused()
    {
        // Completing here would hand the customer to a ringing phone.
        await using var harness = await CoordinatorHarness.StartAsync();
        var customer = await harness.AnswerAnInboundCallAsync("1111");

        var begun = await harness.SubmitAsync(
            new BeginAttendedTransferCommand(customer, "3003") { Id = CommandId.New() });

        var transferId = begun.ShouldBeOfType<CommandResult<TransferId>>().Value;

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.State == AttendedTransferState.DialingConsultation),
            "the consultation should be dialling");

        var result = await harness.SubmitAsync(
            new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.InvalidState);
    }

    [Fact]
    public async Task Cancelling_ends_the_consultation_and_brings_the_customer_back()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        await harness.SubmitAsync(
            new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() });

        // Acceptance scenario E: the workflow is not cancelled until the customer is back and
        // audible. The consultation ending is its own event, so it belongs in the predicate too.
        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.State == AttendedTransferState.Cancelled)
                 && s.Calls.Any(c => c.Id == customer && c.HoldState == HoldState.None && c.OwnsLocalAudio)
                 && s.Calls.Any(c => c.Id == consultation && c.IsTerminal),
            "the customer should be resumed and audible, and the consultation should have ended");

        harness.AudioOwners().ShouldHaveSingleItem().Id.ShouldBe(customer);
    }

    [Fact]
    public async Task A_failed_completion_keeps_both_calls_so_the_agent_can_retry_or_cancel()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.AttendedTransfer,
            SimulatedFaultKind.AcceptThenFail,
            PhoneFailureReason.RemoteRejected));

        await harness.SubmitAsync(
            new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>(
            e => e.Message.Contains("could not be completed", StringComparison.Ordinal));

        notice.Severity.ShouldBe(PhoneNoticeSeverity.Warning);

        // Never silently destroy the original caller.
        harness.Call(customer).IsTerminal.ShouldBeFalse();
        harness.Call(consultation).IsTerminal.ShouldBeFalse();

        harness.Snapshot.AttendedTransfers
            .ShouldHaveSingleItem()
            .State.ShouldBe(AttendedTransferState.ConsultationConnected);
    }

    [Fact]
    public async Task The_workflow_follows_the_consultation_as_it_rings_and_is_answered()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, _, _) = await harness.BeginConsultationAsync("1111", "3003");

        // "Complete transfer" is offered on this state. A workflow stuck at dialling would never
        // offer it, even with the destination on the line.
        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(
                t => t.Id == transferId && t.State == AttendedTransferState.ConsultationConnected),
            "the workflow should report that the consultation was answered");

        harness.Events.OfType<AttendedTransferChangedEvent>().Select(e => e.Transfer.State).ShouldBe(
        [
            AttendedTransferState.Created,
            AttendedTransferState.HoldingOriginal,
            AttendedTransferState.DialingConsultation,
            AttendedTransferState.ConsultationRinging,
            AttendedTransferState.ConsultationConnected,
        ]);
    }

    [Fact]
    public async Task Recovery_that_fails_is_reported_with_its_own_distinct_reason()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, _) = await harness.BeginConsultationAsync("1111", "3003");

        // The consultation ends cleanly, but the customer cannot be brought back.
        harness.Provider.ArmFault(new SimulatedFault(
            SimulatedOperation.Resume, SimulatedFaultKind.Refuse, PhoneFailureReason.MediaFailure));

        await harness.SubmitAsync(
            new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() });

        // The notice follows the state change, so wait for the notice — it is the thing the agent
        // actually sees, and asserting on it after waiting for the state is a race.
        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>(
            e => e.Severity == PhoneNoticeSeverity.Error);

        notice.Failure!.Reason.ShouldBe(PhoneFailureReason.OriginalCallRecoveryFailed);

        var transfer = harness.Snapshot.AttendedTransfers.ShouldHaveSingleItem();

        // A distinct reason on purpose: the customer is still there and cannot be heard.
        transfer.State.ShouldBe(AttendedTransferState.Failed);
        transfer.Failure!.Reason.ShouldBe(PhoneFailureReason.OriginalCallRecoveryFailed);
        harness.Call(customer).IsTerminal.ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_transfer_while_one_is_running_is_refused()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (_, customer, _) = await harness.BeginConsultationAsync("1111", "3003");

        var result = await harness.SubmitAsync(
            new BeginAttendedTransferCommand(customer, "4004") { Id = CommandId.New() });

        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.InvalidState);
    }

    [Fact]
    public async Task Beginning_a_transfer_with_both_lines_occupied_is_refused()
    {
        // With two appearances a consultation needs the other one, so there has to be a line free.
        await using var harness = await CoordinatorHarness.StartAsync();

        var first = await harness.AnswerAnInboundCallAsync("1111");
        var (second, _) = await harness.ReceiveCallAsync("2222");
        await harness.SubmitAsync(new AnswerCallCommand(second) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == second && c.State == CallState.Connected),
            "the second call should connect");

        var result = await harness.SubmitAsync(
            new BeginAttendedTransferCommand(first, "3003") { Id = CommandId.New() });

        result.IsAccepted.ShouldBeFalse();
        result.Failure!.Reason.ShouldBe(PhoneFailureReason.Busy);
    }
}
