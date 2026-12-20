// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// What a phone running for days accumulates.
/// </summary>
/// <remarks>
/// These are the cheap version of a long soak: run enough
/// calls to make an unbounded collection obvious, and assert nothing grows that should not. A leak
/// of one object per call is invisible in a suite that makes three calls and fatal in a shift that
/// makes three hundred.
/// </remarks>
public sealed class LongRunningTests
{
    [Fact]
    public async Task Timers_do_not_accumulate_one_per_ended_call()
    {
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromSeconds(1) },
            WrapUp = new WrapUpPolicy { Duration = TimeSpan.Zero }, // The calls follow each other at once.
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);

        for (var index = 0; index < 20; index++)
        {
            var call = await harness.AnswerAnInboundCallAsync($"555{index:D4}");

            await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });
            await harness.WaitForAsync(
                s => s.Calls.Any(c => c.Id == call && c.IsTerminal),
                $"call {index} should end");

            await harness.AdvanceAsync(TimeSpan.FromSeconds(2));

            await harness.WaitForAsync(
                s => s.Calls.All(c => c.Id != call),
                $"call {index} should be cleared");
        }

        // A one-shot timer per ended call, retained until shutdown, is a slow leak in a phone meant
        // to run for days.
        // Twenty calls, so a timer retained per call would be twenty. A handful still pending is
        // fine; twenty is the leak.
        harness.Coordinator.PendingTimerCount.ShouldBeLessThan(
            5, "timers should be released once they have fired");
    }

    [Fact]
    public async Task Settled_transfers_do_not_stay_in_every_snapshot_forever()
    {
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromSeconds(1) },
            WrapUp = new WrapUpPolicy { Duration = TimeSpan.Zero }, // The calls follow each other at once.
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);

        for (var index = 0; index < 12; index++)
        {
            var call = await harness.AnswerAnInboundCallAsync($"555{index:D4}");

            await harness.SubmitAsync(new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

            await harness.WaitForAsync(
                s => s.Calls.Any(c => c.Id == call && c.IsTerminal),
                $"transfer {index} should complete");

            await harness.AdvanceAsync(TimeSpan.FromSeconds(2));

            await harness.WaitForAsync(
                s => s.Calls.All(c => c.Id != call),
                $"call {index} should be cleared");
        }

        // Every snapshot carries these, so growth here makes each re-hydration more expensive than
        // the last, forever.
        harness.Snapshot.BlindTransfers.Count.ShouldBeLessThan(5);
        harness.Snapshot.Calls.Count.ShouldBeLessThan(5);
    }

    [Fact]
    public async Task A_settled_transfer_stays_visible_while_its_call_is_still_presented()
    {
        // The other half of the rule: it is history only once the call has left the display.
        var options = new CoordinatorOptions
        {
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromMinutes(5) },
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);
        var call = await harness.AnswerAnInboundCallAsync("1111");

        await harness.SubmitAsync(new BlindTransferCommand(call, "3003") { Id = CommandId.New() });

        // The transfer settling and the call ending are separate emissions, so waiting only for the
        // first can resume the test while the call is still connected.
        await harness.WaitForAsync(
            s => s.BlindTransfers.Any(t => t.State == BlindTransferState.Succeeded)
              && s.Calls.Any(c => c.Id == call && c.IsTerminal),
            "the transfer should succeed and the call should end");

        harness.Snapshot.BlindTransfers.ShouldHaveSingleItem();
        harness.Snapshot.Calls.ShouldHaveSingleItem().IsTerminal.ShouldBeTrue();
    }

    [Fact]
    public async Task The_journal_stays_bounded_across_a_long_run()
    {
        var options = new CoordinatorOptions
        {
            JournalCapacity = 64,
            Lines = new TwoLinePolicy { TerminalCallRetention = TimeSpan.FromSeconds(1) },
            WrapUp = new WrapUpPolicy { Duration = TimeSpan.Zero }, // The calls follow each other at once.
        };

        await using var harness = await CoordinatorHarness.StartAsync(options);

        for (var index = 0; index < 25; index++)
        {
            var call = await harness.AnswerAnInboundCallAsync($"555{index:D4}");
            await harness.SubmitAsync(new HangUpCallCommand(call) { Id = CommandId.New() });

            await harness.WaitForAsync(
                s => s.Calls.Any(c => c.Id == call && c.IsTerminal),
                $"call {index} should end");
        }

        harness.Coordinator.Journal.Retained().Count.ShouldBeLessThanOrEqualTo(64);

        // The sequence keeps counting even though the buffer does not grow, which is what lets a
        // reconnecting client tell "nothing happened" from "I missed a great deal".
        harness.Coordinator.Journal.LastSequence.Value.ShouldBeGreaterThan(64);
    }
}
