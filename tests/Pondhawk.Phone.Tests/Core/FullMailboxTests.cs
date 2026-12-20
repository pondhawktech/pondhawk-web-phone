// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>A full mailbox refuses commands out loud and never loses what the phone itself reported.</summary>
public sealed class FullMailboxTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_command_that_does_not_fit_is_refused_instead_of_never_finishing()
    {
        await using var harness = await CoordinatorHarness.StartAsync(new CoordinatorOptions { MailboxCapacity = 1 });
        using var stalled = await StallAsync(harness);

        var refused = await harness.SubmitAsync(Mute(false)).WaitAsync(Patience, Token);
        refused.IsAccepted.ShouldBeFalse();

        stalled.Release();
        (await stalled.Running.WaitAsync(Patience, Token)).IsAccepted.ShouldBeTrue();
        (await stalled.Queued.WaitAsync(Patience, Token)).IsAccepted.ShouldBeTrue();
    }

    [Fact]
    public async Task A_timer_that_fires_while_the_mailbox_is_full_still_takes_effect()
    {
        await using var harness = await CoordinatorHarness.StartAsync(new CoordinatorOptions { MailboxCapacity = 1 });
        var (call, provider) = await harness.ReceiveCallAsync("5551234");
        harness.Provider.RemoteHangUp(provider);
        await harness.WaitForAsync(s => s.Calls.Any(c => c.Id == call && c.IsTerminal), "the call should end");
        await harness.WaitForProviderAsync(() => harness.Coordinator.PendingTimerCount > 0, "the ended call should be timed");

        using var stalled = await StallAsync(harness);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        stalled.Release();

        await harness.WaitForAsync(s => s.Calls.Count == 0, "the ended call should be cleared");
    }

    [Fact]
    public async Task A_hang_up_reported_while_the_mailbox_is_full_is_not_lost()
    {
        await using var harness = await CoordinatorHarness.StartAsync(new CoordinatorOptions { MailboxCapacity = 1 });
        var (first, firstProvider) = await harness.ReceiveCallAsync("5551111");
        var (second, secondProvider) = await harness.ReceiveCallAsync("5552222");

        using var stalled = await StallAsync(harness);
        harness.Provider.RemoteHangUp(firstProvider);
        harness.Provider.RemoteHangUp(secondProvider);

        // Time for the events to reach the full mailbox. Without this the test could only pass.
        await Task.Delay(50, Token);
        stalled.Release();

        await harness.WaitForAsync(
            s => s.Calls.Where(c => c.Id == first || c.Id == second).All(c => c.IsTerminal),
            "both calls should end");
    }

    private static SetMuteCommand Mute(bool muted) => new(muted) { Id = CommandId.New() };

    /// <summary>Stops the loop inside one command and fills the only place in the mailbox with another.</summary>
    private static async Task<Stall> StallAsync(CoordinatorHarness harness)
    {
        var stall = new Stall(harness.Coordinator);
        stall.Running = harness.SubmitAsync(Mute(true));
        await stall.Entered.WaitAsync(Patience, Token);
        stall.Queued = harness.SubmitAsync(Mute(false));
        return stall;
    }

    private sealed class Stall : IDisposable
    {
        private readonly ManualResetEventSlim _gate = new();
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Stall(PhoneCoordinator coordinator) => coordinator.EventEmitted += (_, _) =>
        {
            _entered.TrySetResult();
            _gate.Wait(Patience);
        };

        public Task Entered => _entered.Task;

        public Task<CommandResult> Running { get; set; } = null!;

        public Task<CommandResult> Queued { get; set; } = null!;

        public void Release() => _gate.Set();

        // The gate itself is left to the collector: the loop may still be passing through it.
        public void Dispose() => _gate.Set();
    }
}
