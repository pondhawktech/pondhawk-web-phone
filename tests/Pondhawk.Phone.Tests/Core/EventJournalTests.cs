// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Core;

namespace Pondhawk.Phone.Core.Tests;

/// <summary>
/// The journal decides whether a reconnecting client resumes or starts over, so its boundary cases
/// are the difference between an app showing correct state and an app showing plausible fiction.
/// </summary>
public sealed class EventJournalTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Sequences_are_assigned_monotonically_from_one()
    {
        var journal = new EventJournal(HostInstanceId.New());

        var first = journal.Append(new MuteChangedEvent(true), Now);
        var second = journal.Append(new MuteChangedEvent(false), Now);

        first.Sequence.Value.ShouldBe(1);
        second.Sequence.Value.ShouldBe(2);
        journal.LastSequence.Value.ShouldBe(2);
    }

    [Fact]
    public void The_stamped_event_carries_the_host_instance_and_the_causing_command()
    {
        var host = HostInstanceId.New();
        var command = CommandId.New();
        var journal = new EventJournal(host);

        var stamped = journal.Append(new MuteChangedEvent(true), Now, command);

        stamped.HostInstanceId.ShouldBe(host);
        stamped.CausedBy.ShouldBe(command);
        stamped.Timestamp.ShouldBe(Now);
    }

    [Fact]
    public void A_client_that_is_exactly_current_resumes_with_nothing_to_replay()
    {
        var journal = new EventJournal(HostInstanceId.New());
        journal.Append(new MuteChangedEvent(true), Now);

        var outcome = journal.TryReplayFrom(journal.HostInstanceId, journal.LastSequence, out var events);

        outcome.ShouldBe(ReplayOutcome.Resumable);
        events.ShouldBeEmpty();
    }

    [Fact]
    public void A_client_that_is_behind_but_still_retained_receives_only_what_it_missed()
    {
        var journal = new EventJournal(HostInstanceId.New());
        journal.Append(new MuteChangedEvent(true), Now);
        var position = journal.LastSequence;
        journal.Append(new MuteChangedEvent(false), Now);
        journal.Append(new MuteChangedEvent(true), Now);

        var outcome = journal.TryReplayFrom(journal.HostInstanceId, position, out var events);

        outcome.ShouldBe(ReplayOutcome.Resumable);
        events.Count.ShouldBe(2);
        events[0].Sequence.Value.ShouldBe(2);
        events[1].Sequence.Value.ShouldBe(3);
    }

    [Fact]
    public void A_client_that_connected_before_anything_happened_resumes_rather_than_re_hydrating()
    {
        // The boundary that matters most in practice: a client subscribes to a quiet phone, gets a
        // snapshot at sequence zero, drops, and comes back after something happened. Everything it
        // needs is still retained, so it must resume. Comparing its position against the oldest
        // retained event instead of against the next one it needs would refuse every such client —
        // which is every client that connected before the first call of the day.
        var journal = new EventJournal(HostInstanceId.New());
        var atSubscribe = journal.LastSequence;

        atSubscribe.Value.ShouldBe(0);
        journal.Append(new MuteChangedEvent(true), Now);

        var outcome = journal.TryReplayFrom(journal.HostInstanceId, atSubscribe, out var events);

        outcome.ShouldBe(ReplayOutcome.Resumable);
        events.ShouldHaveSingleItem().Sequence.Value.ShouldBe(1);
    }

    [Fact]
    public void A_client_exactly_one_event_behind_the_retained_window_still_resumes()
    {
        // The other side of the same boundary: the client's next event is the oldest one retained.
        var journal = new EventJournal(HostInstanceId.New(), capacity: 2);

        journal.Append(new MuteChangedEvent(true), Now);
        journal.Append(new MuteChangedEvent(false), Now);
        journal.Append(new MuteChangedEvent(true), Now);

        // Retains 2 and 3; the client saw 1 and needs 2.
        var outcome = journal.TryReplayFrom(journal.HostInstanceId, new EventSequence(1), out var events);

        outcome.ShouldBe(ReplayOutcome.Resumable);
        events.Count.ShouldBe(2);
    }

    [Fact]
    public void A_client_that_has_fallen_outside_the_window_is_told_to_start_over()
    {
        // Bounded on purpose: retaining every event a long-running phone ever emitted is a memory
        // leak with a respectable name. Re-hydrating is cheap and always correct.
        var journal = new EventJournal(HostInstanceId.New(), capacity: 3);

        for (var index = 0; index < 10; index++)
        {
            journal.Append(new MuteChangedEvent(index % 2 == 0), Now);
        }

        var outcome = journal.TryReplayFrom(journal.HostInstanceId, new EventSequence(1), out var events);

        outcome.ShouldBe(ReplayOutcome.JournalGap);
        events.ShouldBeEmpty();
    }

    [Fact]
    public void A_client_from_a_previous_run_of_the_host_is_told_to_start_over()
    {
        var journal = new EventJournal(HostInstanceId.New());
        journal.Append(new MuteChangedEvent(true), Now);

        var outcome = journal.TryReplayFrom(HostInstanceId.New(), new EventSequence(1), out var events);

        outcome.ShouldBe(ReplayOutcome.DifferentHostInstance);
        events.ShouldBeEmpty();
    }

    [Fact]
    public void A_client_claiming_to_have_seen_further_than_the_host_emitted_is_told_to_start_over()
    {
        // Either it is confused or we are. Re-hydrating is the only honest answer.
        var journal = new EventJournal(HostInstanceId.New());
        journal.Append(new MuteChangedEvent(true), Now);

        var outcome = journal.TryReplayFrom(journal.HostInstanceId, new EventSequence(99), out _);

        outcome.ShouldBe(ReplayOutcome.JournalGap);
    }

    [Fact]
    public void Retention_is_bounded_by_capacity()
    {
        var journal = new EventJournal(HostInstanceId.New(), capacity: 4);

        for (var index = 0; index < 20; index++)
        {
            journal.Append(new MuteChangedEvent(true), Now);
        }

        journal.Retained().Count.ShouldBe(4);
        journal.LastSequence.Value.ShouldBe(20);
    }
}

/// <summary>The transition table itself.</summary>
public sealed class CallStateMachineTests
{
    [Theory]
    [InlineData(CallState.Created, CallState.IncomingRinging)]
    [InlineData(CallState.Created, CallState.OutgoingDialing)]
    [InlineData(CallState.OutgoingDialing, CallState.OutgoingRinging)]
    [InlineData(CallState.OutgoingRinging, CallState.Connecting)]
    [InlineData(CallState.IncomingRinging, CallState.Connecting)]
    [InlineData(CallState.Connecting, CallState.Connected)]
    [InlineData(CallState.Connected, CallState.Disconnecting)]
    [InlineData(CallState.Disconnecting, CallState.Disconnected)]
    public void Legal_transitions_are_permitted(CallState from, CallState to) =>
        CallStateMachine.CanTransition(from, to).ShouldBeTrue();

    [Theory]
    [InlineData(CallState.Connected, CallState.IncomingRinging)]
    [InlineData(CallState.Connected, CallState.OutgoingDialing)]
    [InlineData(CallState.Disconnected, CallState.Connected)]
    [InlineData(CallState.Failed, CallState.Connected)]
    [InlineData(CallState.IncomingRinging, CallState.OutgoingRinging)]
    public void Illegal_transitions_are_refused(CallState from, CallState to) =>
        CallStateMachine.CanTransition(from, to).ShouldBeFalse();

    [Theory]
    [InlineData(CallState.Connected)]
    [InlineData(CallState.IncomingRinging)]
    [InlineData(CallState.Disconnected)]
    public void Repeating_the_current_state_is_a_legal_no_op(CallState state)
    {
        // Providers repeat themselves. Treating a repeat as a violation would fill the log with
        // noise that hides the real ones.
        CallStateMachine.CanTransition(state, state).ShouldBeTrue();
    }

    [Fact]
    public void Any_state_can_reach_a_terminal_state_because_the_far_end_can_always_hang_up()
    {
        var nonTerminal = Enum.GetValues<CallState>().Where(s => !CallStateMachine.IsTerminal(s));

        foreach (var state in nonTerminal)
        {
            CallStateMachine.CanTransition(state, CallState.Disconnected).ShouldBeTrue($"{state} to Disconnected");
            CallStateMachine.CanTransition(state, CallState.Failed).ShouldBeTrue($"{state} to Failed");
        }
    }

    [Fact]
    public void Terminal_states_have_no_way_out()
    {
        CallStateMachine.LegalTransitionsFrom(CallState.Disconnected).ShouldBeEmpty();
        CallStateMachine.LegalTransitionsFrom(CallState.Failed).ShouldBeEmpty();
    }
}
