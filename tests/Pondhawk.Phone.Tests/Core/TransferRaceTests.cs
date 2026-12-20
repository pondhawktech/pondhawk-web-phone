// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// The eight transfer races that must be handled explicitly.
/// </summary>
/// <remarks>
/// <para>
/// These are the tests the coordinator's design exists for. Every one of them is a moment when the
/// far end does something at the worst possible instant, and the answer must never be "the customer
/// was dropped" or "the phone says something that is not true".
/// </para>
/// <para>
/// They are reachable at all because the loop never awaits a provider call: an event can be
/// processed while an operation is still outstanding. A design that parked inside the provider
/// would make most of these untestable rather than merely untested.
/// </para>
/// </remarks>
public sealed class TransferRaceTests
{
    [Fact]
    public async Task The_caller_hangs_up_while_the_consultation_is_dialling()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (customer, customerCall) = await harness.ReceiveCallAsync("1111");

        await harness.SubmitAsync(new AnswerCallCommand(customer) { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == customer && c.State == CallState.Connected),
            "the customer should connect");

        await harness.SubmitAsync(new BeginAttendedTransferCommand(customer, "3003") { Id = CommandId.New() });
        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.State == AttendedTransferState.DialingConsultation),
            "the consultation should be dialling");

        harness.Provider.RemoteHangUp(customerCall);

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.State == AttendedTransferState.Cancelled),
            "the transfer should be abandoned, not left dangling");

        // There is nobody left to transfer. The phone must not claim otherwise.
        harness.Call(customer).IsTerminal.ShouldBeTrue();
        harness.Snapshot.AttendedTransfers.ShouldHaveSingleItem()
            .State.ShouldNotBe(AttendedTransferState.Completed);
    }

    [Fact]
    public async Task The_caller_hangs_up_while_the_consultation_is_connected()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        harness.Provider.RemoteHangUp(harness.Provider.FindByRemoteNumber("1111")!.Value);

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.Id == transferId && t.State == AttendedTransferState.Cancelled)
              && s.Calls.Any(c => c.Id == customer && c.IsTerminal),
            "the transfer should be abandoned and the caller gone");

        // The colleague is still on the line. That call is now the agent's own business, not a
        // casualty of the abandoned transfer.
        harness.Call(consultation).IsTerminal.ShouldBeFalse();
        harness.Call(customer).IsTerminal.ShouldBeTrue();
    }

    [Fact]
    public async Task The_consultation_party_hangs_up_before_completion()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        harness.Provider.RemoteHangUp(harness.Provider.FindByRemoteNumber("3003")!.Value);

        // The colleague declined. The customer has been on hold this whole time and must come back.
        //
        // The workflow passes through RecoveringOriginal on the way to Cancelled, and the customer
        // regains audio during that recovery — so waiting only for the customer resumes the test
        // one emission before the transfer settles.
        await harness.WaitForAsync(
            s => s.Calls.Any(c => c.Id == customer && c.HoldState == HoldState.None && c.OwnsLocalAudio)
              && s.Calls.Any(c => c.Id == consultation && c.IsTerminal)
              && s.AttendedTransfers.Any(t => t.Id == transferId
                                           && t.State == AttendedTransferState.Cancelled),
            "the customer should be brought back and audible, and the transfer abandoned");

        harness.Call(consultation).IsTerminal.ShouldBeTrue();
        harness.Snapshot.AttendedTransfers.First(t => t.Id == transferId)
            .State.ShouldBe(AttendedTransferState.Cancelled);
    }

    [Fact]
    public async Task Both_calls_terminate_nearly_simultaneously()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        // Back to back, with no chance for the runtime to settle in between.
        harness.Provider.RemoteHangUp(harness.Provider.FindByRemoteNumber("1111")!.Value);
        harness.Provider.RemoteHangUp(harness.Provider.FindByRemoteNumber("3003")!.Value);

        await harness.WaitForAsync(
            s => s.Calls.Where(c => c.Id == customer || c.Id == consultation).All(c => c.IsTerminal),
            "both calls should end");

        var transfer = harness.Snapshot.AttendedTransfers.First(t => t.Id == transferId);

        // Whichever arrived first, the workflow must be finished and must not claim success.
        transfer.State.ShouldBeOneOf(AttendedTransferState.Cancelled, AttendedTransferState.Failed);
        harness.AudioOwners().ShouldBeEmpty();
        harness.ThrowIfInvariantViolated();
    }

    [Fact]
    public async Task The_user_cancels_while_the_provider_is_reporting_success()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, consultation) = await harness.BeginConsultationAsync("1111", "3003");

        // Completion is accepted and the success event is already on its way when the user changes
        // their mind. Both messages reach the same loop, so one of them wins — and the phone must
        // end up describing whichever actually happened.
        await harness.SubmitAsync(new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });
        await harness.SubmitAsync(new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() });

        // The workflow settling and the calls taking their final disposition are separate emissions,
        // so waiting only for the first can resume the test between them and read a disposition
        // that has not been written yet. Both outcomes are waited for in full here.
        await harness.WaitForAsync(
            s =>
            {
                var settled = s.AttendedTransfers.FirstOrDefault(t => t.Id == transferId);
                if (settled is null || !IsFinished(settled.State))
                {
                    return false;
                }

                var customerCall = s.Calls.FirstOrDefault(c => c.Id == customer);
                var consultationCall = s.Calls.FirstOrDefault(c => c.Id == consultation);
                if (customerCall is null || consultationCall is null)
                {
                    return false;
                }

                return settled.State == AttendedTransferState.Completed
                    ? customerCall.Disposition == CallDisposition.AttendedTransferred
                        && consultationCall.Disposition == CallDisposition.AttendedTransferred
                    : !customerCall.IsTerminal;
            },
            "the workflow and both calls should reach a settled state together");

        var transfer = harness.Snapshot.AttendedTransfers.First(t => t.Id == transferId);

        if (transfer.State == AttendedTransferState.Completed)
        {
            // The transfer landed first. Both appearances clear and the customer is with the
            // colleague — cancelling afterwards must not resurrect anything.
            harness.Call(customer).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
            harness.Call(consultation).Disposition.ShouldBe(CallDisposition.AttendedTransferred);
        }
        else
        {
            // The cancel won. The customer must be back, not stranded on hold.
            harness.Call(customer).IsTerminal.ShouldBeFalse();
        }

        harness.ThrowIfInvariantViolated();
    }

    [Fact]
    public async Task The_network_is_lost_during_a_transfer()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, _) = await harness.BeginConsultationAsync("1111", "3003");

        harness.Provider.LoseNetwork();

        await harness.SubmitAsync(new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        var notice = await harness.WaitForEventAsync<PhoneNoticeEvent>(
            e => e.Failure?.Reason == PhoneFailureReason.NetworkUnavailable
                 || e.Message.Contains("could not be completed", StringComparison.Ordinal));

        notice.ShouldNotBeNull();

        // Nothing was handed anywhere, so both parties are still where they were.
        harness.Call(customer).IsTerminal.ShouldBeFalse();
        harness.Snapshot.AttendedTransfers.First(t => t.Id == transferId)
            .State.ShouldNotBe(AttendedTransferState.Completed);
    }

    [Fact]
    public async Task The_host_shuts_down_in_the_middle_of_a_transfer()
    {
        var harness = await CoordinatorHarness.StartAsync();
        var (transferId, _, _) = await harness.BeginConsultationAsync("1111", "3003");

        await harness.SubmitAsync(new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        // Shutting down with a transfer outstanding must be orderly rather than an exception on the
        // way out — a crash here is what loses the crash metadata that would explain it.
        await Should.NotThrowAsync(async () => await harness.Coordinator.StopAsync(TestContext.Current.CancellationToken));

        // And a command arriving afterwards is refused rather than throwing at the caller.
        var afterwards = await harness.Coordinator.SubmitAsync(
            new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() },
            TestContext.Current.CancellationToken);

        afterwards.IsAccepted.ShouldBeFalse();

        await harness.Coordinator.DisposeAsync();
    }

    [Fact]
    public async Task A_duplicate_complete_is_answered_without_transferring_twice()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, _, _) = await harness.BeginConsultationAsync("1111", "3003");

        var first = await harness.SubmitAsync(
            new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.Id == transferId && t.State == AttendedTransferState.Completed),
            "the transfer should complete");

        var second = await harness.SubmitAsync(
            new CompleteAttendedTransferCommand(transferId) { Id = CommandId.New() });

        first.IsAccepted.ShouldBeTrue();

        // The runtime deduplicates by state, not only by command identifier: a finished workflow
        // cannot be completed again whatever identifier the second attempt carries.
        second.IsAccepted.ShouldBeFalse();
        second.Failure!.Reason.ShouldBe(PhoneFailureReason.NotFound);

        harness.Events.OfType<AttendedTransferChangedEvent>()
            .Count(e => e.Transfer.State == AttendedTransferState.Completed)
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_duplicate_cancel_is_answered_without_disturbing_the_recovered_call()
    {
        await using var harness = await CoordinatorHarness.StartAsync();
        var (transferId, customer, _) = await harness.BeginConsultationAsync("1111", "3003");

        await harness.SubmitAsync(new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() });

        await harness.WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.Id == transferId && t.State == AttendedTransferState.Cancelled)
                 && s.Calls.Any(c => c.Id == customer && c.OwnsLocalAudio),
            "the customer should be back");

        var second = await harness.SubmitAsync(
            new CancelAttendedTransferCommand(transferId) { Id = CommandId.New() });

        second.IsAccepted.ShouldBeFalse();

        // The second cancel must not hang up the call the first one just rescued.
        harness.Call(customer).IsTerminal.ShouldBeFalse();
        harness.Call(customer).OwnsLocalAudio.ShouldBeTrue();
    }

    private static bool IsFinished(AttendedTransferState state) =>
        state is AttendedTransferState.Completed
            or AttendedTransferState.Cancelled
            or AttendedTransferState.Failed;
}
