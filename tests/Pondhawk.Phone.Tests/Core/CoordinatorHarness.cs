// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Time.Testing;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.Providers;
using Pondhawk.Phone.Simulation;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// A coordinator wired to a simulated stack on a manual clock.
/// </summary>
/// <remarks>
/// <para>
/// No test using this sleeps. Waiting is event-driven: <see cref="WaitForAsync"/> completes the
/// instant the coordinator emits an event satisfying the condition, and its timeout exists only so
/// a genuine failure reports rather than hangs.
/// </para>
/// <para>
/// The harness also checks the exactly-one-active-audio invariant after every single event, not
/// just at the end of a test. A momentary violation during a transition is precisely the bug that
/// would bridge two customers to each other, and checking only at rest would miss it.
/// </para>
/// </remarks>
internal sealed class CoordinatorHarness : IAsyncDisposable
{
    // Only ever reached when something is genuinely stuck: every wait is event-driven and settles
    // in milliseconds. Generous because six test assemblies run in parallel, and a loaded machine
    // should produce a slow test rather than a false failure.
    private static readonly TimeSpan Failsafe = TimeSpan.FromSeconds(20);

    private readonly List<PhoneEvent> _events = [];
    private readonly Lock _gate = new();
    private readonly List<(Func<PhoneSnapshot, bool> Predicate, TaskCompletionSource Completion)> _waiters = [];
    private readonly List<(Func<PhoneEvent, bool> Predicate, Action<PhoneEvent> Complete)> _eventWaiters = [];
    private string? _invariantViolation;

    private CoordinatorHarness(FakeTimeProvider time, SimulationPhoneProvider provider, PhoneCoordinator coordinator)
    {
        Time = time;
        Provider = provider;
        Coordinator = coordinator;
        Coordinator.EventEmitted += OnEventEmitted;
    }

    public FakeTimeProvider Time { get; }

    public SimulationPhoneProvider Provider { get; }

    public PhoneCoordinator Coordinator { get; }

    public PhoneSnapshot Snapshot => Coordinator.CurrentSnapshot;

    public IReadOnlyList<PhoneEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return [.. _events];
            }
        }
    }

    public static async Task<CoordinatorHarness> StartAsync(
        CoordinatorOptions? options = null,
        SimulationOptions? simulation = null)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 8, 6, 12, 0, 0, TimeSpan.Zero));
        var provider = new SimulationPhoneProvider(simulation, time);

        var coordinator = new PhoneCoordinator(
            provider,
            HostInstanceId.New(),
            options,
            time,
            provider);

        var harness = new CoordinatorHarness(time, provider, coordinator);
        await coordinator.StartAsync(new ProviderStartOptions());
        return harness;
    }

    public Task<CommandResult> SubmitAsync(PhoneCommand command) => Coordinator.SubmitAsync(command);

    /// <summary>Registers the primary identity and waits for it to be reported as registered.</summary>
    public async Task RegisterAsync()
    {
        var result = await SubmitAsync(new RegisterCommand(
            new RegistrationRequest(AccountId.Primary, "1001", "example.test", "secret"))
        {
            Id = CommandId.New(),
        });

        result.IsAccepted.ShouldBeTrue();

        await WaitForAsync(
            snapshot => snapshot.Registrations.Any(r => r.State == RegistrationState.Registered),
            "the account should register");
    }

    /// <summary>Places a call and waits for the far end to start alerting.</summary>
    public async Task<(CallId Call, ProviderCallId Provider)> DialAsync(string destination)
    {
        var before = Provider.KnownCalls.Count;

        var result = await SubmitAsync(
            new MakeCallCommand(new DialRequest(destination, AccountId.Primary)) { Id = CommandId.New() });

        result.IsAccepted.ShouldBeTrue(Describe());
        var callId = result.ShouldBeOfType<CommandResult<CallId>>().Value;

        await WaitForAsync(
            s => s.Calls.Any(c => c.Id == callId && c.State == CallState.OutgoingRinging),
            $"the call to {destination} should start alerting");

        var provider = Provider.KnownCalls.Skip(before).First();
        return (callId, provider);
    }

    /// <summary>Delivers an inbound call and waits for it to ring.</summary>
    public async Task<(CallId Call, ProviderCallId Provider)> ReceiveCallAsync(string from)
    {
        var provider = Provider.InjectIncomingCall(from);

        await WaitForAsync(
            s => s.Calls.Any(c => c.RemoteParty.Number == from && c.State == CallState.IncomingRinging),
            $"the call from {from} should ring");

        var call = Snapshot.Calls.First(c => c.RemoteParty.Number == from && c.State == CallState.IncomingRinging);
        return (call.Id, provider);
    }

    /// <summary>Delivers an inbound call, answers it, and waits for it to connect.</summary>
    public async Task<CallId> AnswerAnInboundCallAsync(string from)
    {
        var (call, _) = await ReceiveCallAsync(from);

        await SubmitAsync(new AnswerCallCommand(call) { Id = CommandId.New() });

        await WaitForAsync(
            s => s.Calls.Any(c => c.Id == call && c.State == CallState.Connected),
            $"the call from {from} should connect");

        return call;
    }

    /// <summary>
    /// Answers an inbound call, begins an attended transfer, and waits until the destination has
    /// answered the consultation.
    /// </summary>
    public async Task<(TransferId Transfer, CallId Customer, CallId Consultation)> BeginConsultationAsync(
        string from,
        string destination)
    {
        var customer = await AnswerAnInboundCallAsync(from);

        var begun = await SubmitAsync(
            new BeginAttendedTransferCommand(customer, destination) { Id = CommandId.New() });

        begun.IsAccepted.ShouldBeTrue(Describe());
        var transferId = begun.ShouldBeOfType<CommandResult<TransferId>>().Value;

        // Wait for the consultation to be *alerting*, not merely created. The runtime names a call
        // before the provider does — that is what CallToken exists for — so a consultation that
        // exists in the snapshot may not yet exist in the simulated stack. Ringing only ever comes
        // from a provider event, so by then it certainly does.
        await WaitForAsync(
            s => s.AttendedTransfers.Any(t => t.Id == transferId && t.ConsultationCallId is not null)
                 && s.Calls.Any(c => c.RemoteParty.Number == destination && c.State == CallState.OutgoingRinging),
            $"the consultation to {destination} should be alerting");

        var consultationId = Snapshot.AttendedTransfers.First(t => t.Id == transferId).ConsultationCallId!.Value;

        var providerCall = Provider.FindByRemoteNumber(destination)
            ?? throw new InvalidOperationException(
                $"The simulated stack has no call to {destination}.{Environment.NewLine}{Describe()}");

        Provider.RemoteAnswer(providerCall);

        await WaitForAsync(
            s => s.Calls.Any(c => c.Id == consultationId && c.State == CallState.Connected),
            "the consultation should connect");

        return (transferId, customer, consultationId);
    }

    /// <summary>
    /// Waits until the authoritative state satisfies a condition.
    /// </summary>
    /// <remarks>
    /// <b>The predicate must contain everything the following assertions check.</b> One logical
    /// change produces several events — a hold emits the call's hold state, the line's state and
    /// the release of the audio devices separately — so waiting for the first and asserting the
    /// third is a race. The intermediate snapshots are honest, just incomplete. This has been the
    /// cause of every flaky test in this suite so far, without exception.
    /// </remarks>
    /// <param name="predicate">Everything that must be true before the test continues.</param>
    /// <param name="because">What is being waited for, reported on timeout.</param>
    public async Task WaitForAsync(Func<PhoneSnapshot, bool> predicate, string because)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (predicate(Snapshot))
            {
                return;
            }

            _waiters.Add((predicate, completion));
        }

        var finished = await Task.WhenAny(completion.Task, Task.Delay(Failsafe));

        if (finished != completion.Task)
        {
            throw new TimeoutException(
                $"Timed out waiting: {because}.{Environment.NewLine}{Describe()}");
        }

        ThrowIfInvariantViolated();
    }

    /// <summary>
    /// Waits until the coordinator emits a matching event.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="WaitForAsync"/> on purpose. Waiting on state and then asserting on
    /// events is a race: the loop may emit several events in sequence, and a state-based wait can
    /// resume the test between two of them. A test that asserts a notice was raised must wait for
    /// the notice.
    /// </remarks>
    public async Task<TEvent> WaitForEventAsync<TEvent>(Func<TEvent, bool>? predicate = null)
        where TEvent : PhoneEvent
    {
        predicate ??= _ => true;

        var completion = new TaskCompletionSource<TEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            var existing = _events.OfType<TEvent>().FirstOrDefault(predicate);
            if (existing is not null)
            {
                return existing;
            }

            _eventWaiters.Add((
                candidate => candidate is TEvent typed && predicate(typed),
                phoneEvent => completion.TrySetResult((TEvent)phoneEvent)));
        }

        var finished = await Task.WhenAny(completion.Task, Task.Delay(Failsafe));

        if (finished != completion.Task)
        {
            throw new TimeoutException(
                $"Timed out waiting for a {typeof(TEvent).Name}.{Environment.NewLine}{Describe()}");
        }

        ThrowIfInvariantViolated();
        return await completion.Task;
    }

    /// <summary>
    /// Waits for something to become true on the provider's side of the boundary.
    /// </summary>
    /// <remarks>
    /// The coordinator dispatches provider calls without blocking its loop, so "the provider was
    /// told" is not observable in the snapshot and cannot be waited on with an event. Polling is
    /// the honest way to express it.
    /// </remarks>
    public async Task WaitForProviderAsync(Func<bool> condition, string because)
    {
        ArgumentNullException.ThrowIfNull(condition);

        var deadline = DateTime.UtcNow + Failsafe;

        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"Timed out waiting: {because}.{Environment.NewLine}{Describe()}");
    }

    /// <summary>Advances the manual clock, then lets the loop settle.</summary>
    public async Task AdvanceAsync(TimeSpan amount)
    {
        Time.Advance(amount);

        // The clock fires timers synchronously; the resulting messages are processed on the loop.
        // Submitting a command that is guaranteed to be handled gives a deterministic barrier
        // without waiting on wall-clock time.
        await SubmitAsync(new SetMuteCommand(Snapshot.IsMuted) { Id = CommandId.New() });
    }

    public PhoneCallSnapshot Call(CallId id) =>
        Snapshot.Calls.FirstOrDefault(c => c.Id == id)
        ?? throw new InvalidOperationException($"No call {id}.{Environment.NewLine}{Describe()}");

    public PhoneCallSnapshot? CallOnLine(int lineNumber)
    {
        var line = Snapshot.Lines.First(l => l.Number == lineNumber);
        return line.CallId is null ? null : Snapshot.Calls.FirstOrDefault(c => c.Id == line.CallId.Value);
    }

    public IReadOnlyList<PhoneCallSnapshot> AudioOwners() =>
        [.. Snapshot.Calls.Where(c => c.OwnsLocalAudio)];

    public string Describe()
    {
        var snapshot = Snapshot;
        var lines = string.Join(
            ", ",
            snapshot.Lines.Select(l => $"L{l.Number}={l.State}{(l.OwnsLocalAudio ? "*" : string.Empty)}"));

        var calls = string.Join(
            Environment.NewLine,
            snapshot.Calls.Select(c =>
                $"  {c.Id} {c.Direction} {c.State} hold={c.HoldState} pending={c.PendingOperation} " +
                $"audio={c.OwnsLocalAudio} line={c.LineNumber} disposition={c.Disposition}"));

        return $"Lines: {lines}{Environment.NewLine}Calls:{Environment.NewLine}{calls}";
    }

    public void ThrowIfInvariantViolated()
    {
        lock (_gate)
        {
            if (_invariantViolation is not null)
            {
                throw new InvalidOperationException(_invariantViolation);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Coordinator.EventEmitted -= OnEventEmitted;
        await Coordinator.DisposeAsync();
        ThrowIfInvariantViolated();
    }

    private void OnEventEmitted(object? sender, PhoneEvent phoneEvent)
    {
        List<TaskCompletionSource> ready = [];
        List<Action<PhoneEvent>> eventReady = [];

        lock (_gate)
        {
            _events.Add(phoneEvent);

            var owners = phoneEvent is CallChangedEvent or CallAddedEvent or CallEndedEvent
                ? Coordinator.CurrentSnapshot.Calls.Count(c => c.OwnsLocalAudio)
                : 0;

            if (owners > 1 && _invariantViolation is null)
            {
                _invariantViolation =
                    $"Two calls owned local audio at once after {phoneEvent.GetType().Name} " +
                    $"(sequence {phoneEvent.Sequence}).{Environment.NewLine}{Describe()}";
            }

            var snapshot = Coordinator.CurrentSnapshot;

            for (var index = _waiters.Count - 1; index >= 0; index--)
            {
                if (_waiters[index].Predicate(snapshot))
                {
                    ready.Add(_waiters[index].Completion);
                    _waiters.RemoveAt(index);
                }
            }

            for (var index = _eventWaiters.Count - 1; index >= 0; index--)
            {
                if (_eventWaiters[index].Predicate(phoneEvent))
                {
                    eventReady.Add(_eventWaiters[index].Complete);
                    _eventWaiters.RemoveAt(index);
                }
            }
        }

        foreach (var completion in ready)
        {
            completion.TrySetResult();
        }

        foreach (var complete in eventReady)
        {
            complete(phoneEvent);
        }
    }
}
