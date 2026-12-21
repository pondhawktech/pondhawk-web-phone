// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.InProcess.Tests;

/// <summary>The host is told everything that happens on the phone, in order, and nothing it does can hold the phone up.</summary>
public sealed class PhoneActivityFeedTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly CallQuality Measured = new(0.5, 12, 40);

    private readonly SimulationPhoneProvider _far = new(new SimulationOptions { RecordsCalls = true, Quality = Measured });
    private readonly InProcessPhoneClient _phone;

    public PhoneActivityFeedTests() => _phone = new InProcessPhoneClient(_far);

    public async ValueTask DisposeAsync()
    {
        await _phone.DisposeAsync();
        await _far.DisposeAsync();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_call_is_told_from_start_to_end_with_its_quality()
    {
        var history = new History();
        await using var feed = await StartAsync(history);

        var far = _far.InjectIncomingCall("2001");
        var call = await WaitForCallAsync(CallState.IncomingRinging);
        (await _phone.AnswerAsync(call, Token)).IsAccepted.ShouldBeTrue();
        await WaitAsync(() => history.Has<CallAnswered>());
        await _phone.HoldAsync(call, Token);
        await WaitAsync(() => history.Has<CallHeld>());
        await _phone.ResumeAsync(call, Token);
        await WaitAsync(() => history.Has<CallResumed>());
        await _phone.SetMutedAsync(true, Token);
        await _phone.SetMutedAsync(false, Token);
        await WaitAsync(() => history.Has<CallUnmuted>());
        _far.RemoteHangUp(far);
        await WaitAsync(() => history.Has<CallEnded>());

        history.Calls().ShouldBe(
            ["CallStarted", "CallAnswered", "CallHeld", "CallResumed", "CallMuted", "CallUnmuted", "CallEnded"]);
        var ended = history.Of<CallEnded>().Single();
        ended.Call.Disposition.ShouldBe(CallDisposition.RemoteHangUp);
        ended.Quality.ShouldBe(Measured);
        ended.TalkTime.ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
        history.Of<CallHeld>().Single().ByOtherParty.ShouldBeFalse();
        history.All.Select(a => a.At).ShouldBeInOrder();
    }

    [Fact]
    public async Task A_transfer_and_a_refused_call_are_told()
    {
        var history = new History();
        await using var feed = await StartAsync(history);

        _far.InjectIncomingCall("2001");
        var call = await WaitForCallAsync(CallState.IncomingRinging);
        await _phone.AnswerAsync(call, Token);
        await WaitAsync(() => history.Has<CallAnswered>());
        await _phone.BlindTransferAsync(call, "2002", Token);
        await WaitAsync(() => history.Has<CallTransferred>() && history.Has<CallEnded>());

        await _phone.SetDoNotDisturbAsync(true, Token);
        _far.InjectIncomingCall("2003");
        await WaitAsync(() => history.Of<CallEnded>().Count() == 2);

        history.Of<CallTransferStarted>().Single().ShouldSatisfyAllConditions(
            started => started.Destination.ShouldBe("2002"),
            started => started.Attended.ShouldBeFalse());
        history.Of<CallEnded>().First().Call.Disposition.ShouldBe(CallDisposition.BlindTransferred);
        history.Of<DoNotDisturbChanged>().Single().Enabled.ShouldBeTrue();
        var refused = history.Of<CallEnded>().Last();
        refused.Call.Disposition.ShouldBe(CallDisposition.RefusedDoNotDisturb);
        refused.Quality.ShouldBeNull("it never connected");
        history.Of<CallStarted>().Count(started => started.Call.RemoteParty.Number == "2003").ShouldBe(1);
    }

    [Fact]
    public async Task A_listener_that_subscribes_late_learns_the_phone_as_it_is()
    {
        _far.InjectIncomingCall("2001");
        var call = await WaitForCallAsync(CallState.IncomingRinging);
        await using var feed = new PhoneActivityFeed(_phone, []);
        var late = new History();

        using var subscription = feed.Subscribe(late);

        await WaitAsync(() => late.Has<CallStarted>()
            && late.Of<RegistrationChanged>().LastOrDefault()?.Registration.State == RegistrationState.Registered);
        late.Of<CallStarted>().Single().Call.Id.ShouldBe(call);
    }

    [Fact]
    public async Task A_slow_listener_holds_up_neither_the_phone_nor_another_listener()
    {
        var stuck = new Stuck();
        var quick = new History();
        await using var feed = await StartAsync(stuck, quick);
        await WaitAsync(() => stuck.Entered);

        _far.InjectIncomingCall("2001");
        var call = await WaitForCallAsync(CallState.IncomingRinging);
        (await _phone.AnswerAsync(call, Token)).IsAccepted.ShouldBeTrue();

        await WaitAsync(() => quick.Has<CallAnswered>());
        stuck.Handled.ShouldBe(0);
        stuck.Release();
        await WaitAsync(() => stuck.Handled > 2);
    }

    [Fact]
    public async Task A_listener_that_throws_is_given_the_next_event()
    {
        var thrower = new Thrower();
        await using var feed = await StartAsync(thrower);

        _far.InjectIncomingCall("2001");
        await WaitForCallAsync(CallState.IncomingRinging);

        await WaitAsync(() => thrower.Seen.Contains(nameof(CallStarted)));
        thrower.Seen.Count.ShouldBeGreaterThan(1, "the first event threw, and the next came anyway");
    }

    [Fact]
    public async Task A_listener_too_far_behind_loses_the_oldest_and_is_told_how_many()
    {
        var stuck = new Stuck { On = activity => activity is DoNotDisturbChanged };
        await using var feed = await StartAsync(new PhoneActivityFeed(_phone, [stuck], null, capacity: 2));
        await _phone.SetDoNotDisturbAsync(true, Token);
        await WaitAsync(() => stuck.Entered);

        // Five more while the listener is stuck on the first: the queue keeps the newest two.
        foreach (var enabled in new[] { false, true, false, true, false })
        {
            await _phone.SetDoNotDisturbAsync(enabled, Token);
        }

        await WaitAsync(() => _phone.CurrentSnapshot!.DoNotDisturb == false);
        await Task.Delay(100, Token);
        stuck.Release();

        await WaitAsync(() => stuck.Has<ListenerFellBehind>() && stuck.Of<DoNotDisturbChanged>().Count() == 3);
        stuck.Of<ListenerFellBehind>().Single().Dropped.ShouldBe(3);
        stuck.Of<DoNotDisturbChanged>().Select(changed => changed.Enabled).ShouldBe([true, true, false]);
    }

    [Fact]
    public async Task Disposing_hands_out_what_is_queued_first()
    {
        var history = new History { Delay = TimeSpan.FromMilliseconds(50) };
        var feed = await StartAsync(history);
        _far.InjectIncomingCall("2001");
        await WaitForCallAsync(CallState.IncomingRinging);
        await Task.Delay(20, Token);

        await feed.DisposeAsync();

        history.Has<CallStarted>().ShouldBeTrue();
    }

    private Task<PhoneActivityFeed> StartAsync(params IPhoneListener[] listeners) =>
        StartAsync(new PhoneActivityFeed(_phone, listeners));

    private async Task<PhoneActivityFeed> StartAsync(PhoneActivityFeed feed)
    {
        feed.Start();
        await _phone.ConnectAsync(Token);
        await _phone.RegisterAsync(new RegistrationRequest(AccountId.Primary, "110", "example.test", "secret"), Token);
        await WaitAsync(() => _phone.CurrentSnapshot?.Registrations.Any(r => r.State == RegistrationState.Registered) == true);
        return feed;
    }

    private async Task<CallId> WaitForCallAsync(CallState state)
    {
        if (_phone.CurrentSnapshot is null)
        {
            await _phone.ConnectAsync(Token);
            await _phone.RegisterAsync(new RegistrationRequest(AccountId.Primary, "110", "example.test", "secret"), Token);
        }

        CallId? found = null;
        await WaitAsync(() => (found = _phone.CurrentSnapshot?.Calls.FirstOrDefault(c => c.State == state)?.Id) is not null);
        return found!.Value;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Patience;
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, "it did not happen in time");
            await Task.Delay(10, Token);
        }
    }

    private class History : IPhoneListener
    {
        private readonly List<PhoneActivity> _all = [];

        public TimeSpan Delay { get; init; }

        public IReadOnlyList<PhoneActivity> All
        {
            get
            {
                lock (_all)
                {
                    return [.. _all];
                }
            }
        }

        public virtual async Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            lock (_all)
            {
                _all.Add(activity);
            }
        }

        public bool Has<T>() => All.OfType<T>().Any();

        public IEnumerable<T> Of<T>() => All.OfType<T>();

        public string[] Calls() => [.. All.OfType<CallActivity>()
            .Where(a => a is not CallRecordingStarted and not CallRecordingPaused and not CallRecordingResumed and not CallRecordingStopped)
            .Select(a => a.GetType().Name)];
    }

    private sealed class Stuck : History
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<PhoneActivity, bool> On { get; init; } = _ => true;

        public bool Entered { get; private set; }

        public int Handled => All.Count;

        public void Release() => _released.TrySetResult();

        public override async Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
        {
            if (On(activity) || Entered)
            {
                Entered = true;
                await _released.Task.WaitAsync(cancellationToken);
            }

            await base.OnEventAsync(activity, cancellationToken);
        }
    }

    private sealed class Thrower : IPhoneListener
    {
        public List<string> Seen { get; } = [];

        public Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
        {
            Seen.Add(activity.GetType().Name);
            return Seen.Count == 1 ? throw new InvalidOperationException("The host's listener failed.") : Task.CompletedTask;
        }
    }
}
