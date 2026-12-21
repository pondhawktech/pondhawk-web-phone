// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Core;

/// <summary>The outcome of asking the journal to resume a client from a known position.</summary>
internal enum ReplayOutcome
{
    /// <summary>The position is retained. The returned events carry the client forward.</summary>
    Resumable = 0,

    /// <summary>
    /// The events between the client's position and now are no longer retained, so the client
    /// must re-hydrate from a snapshot.
    /// </summary>
    JournalGap = 1,

    /// <summary>
    /// The client's position belongs to a different run of the phone. Every identifier it holds is
    /// stale.
    /// </summary>
    DifferentHostInstance = 2
}

/// <summary>
/// A bounded record of everything the runtime has asserted, newest last.
/// </summary>
/// <remarks>
/// <para>
/// Written only from the coordinator's loop, so it needs no locking on the write path. Reads come
/// from other threads, so the buffer is guarded for readers only.
/// </para>
/// <para>
/// Bounded on purpose. A phone that has been up for days holding every event it ever emitted is a
/// memory leak with a respectable name. When a client falls outside the window it re-hydrates,
/// which is cheap and always correct.
/// </para>
/// </remarks>
internal sealed class EventJournal
{
    private readonly Lock _gate = new();
    private readonly Queue<PhoneEvent> _events;
    private readonly int _capacity;
    private EventSequence _lastSequence = EventSequence.None;

    /// <summary>Creates a journal for one run of the phone.</summary>
    /// <param name="hostInstanceId">The run this journal belongs to.</param>
    /// <param name="capacity">How many events to retain.</param>
    public EventJournal(HostInstanceId hostInstanceId, int capacity = 2048)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

        HostInstanceId = hostInstanceId;
        _capacity = capacity;
        _events = new Queue<PhoneEvent>(capacity);
    }

    /// <summary>The run of the phone this journal belongs to.</summary>
    public HostInstanceId HostInstanceId { get; }

    /// <summary>The position of the most recently appended event.</summary>
    public EventSequence LastSequence
    {
        get
        {
            lock (_gate)
            {
                return _lastSequence;
            }
        }
    }

    /// <summary>
    /// Stamps an event with the next sequence position and retains it.
    /// </summary>
    /// <remarks>
    /// Called only from the coordinator's loop. Because that loop is the single writer, the
    /// sequence is monotonic without a compare-and-swap anywhere.
    /// </remarks>
    /// <param name="event">The event to record. Its stamp fields are overwritten here.</param>
    /// <param name="timestamp">When the event occurred.</param>
    /// <param name="causedBy">The command that caused it, when one did.</param>
    /// <returns>The stamped event.</returns>
    public PhoneEvent Append(PhoneEvent @event, DateTimeOffset timestamp, CommandId? causedBy = null)
    {
        ArgumentNullException.ThrowIfNull(@event);

        lock (_gate)
        {
            _lastSequence = _lastSequence.Next();

            var stamped = @event with
            {
                HostInstanceId = HostInstanceId,
                Sequence = _lastSequence,
                Timestamp = timestamp,
                CausedBy = causedBy,
            };

            _events.Enqueue(stamped);
            while (_events.Count > _capacity)
            {
                _events.Dequeue();
            }

            return stamped;
        }
    }

    /// <summary>
    /// Returns the events a client needs to catch up from a known position.
    /// </summary>
    /// <param name="hostInstanceId">The run the client last saw.</param>
    /// <param name="lastSequence">The last position the client observed.</param>
    /// <param name="events">The events after that position, when resumable.</param>
    /// <returns>Whether the client can resume, and if not, why not.</returns>
    public ReplayOutcome TryReplayFrom(
        HostInstanceId hostInstanceId,
        EventSequence lastSequence,
        out IReadOnlyList<PhoneEvent> events)
    {
        events = [];

        if (hostInstanceId != HostInstanceId)
        {
            return ReplayOutcome.DifferentHostInstance;
        }

        lock (_gate)
        {
            if (lastSequence > _lastSequence)
            {
                // The client claims to have seen further than the phone has emitted. Either it is
                // confused or we are; re-hydrating is the only honest answer.
                return ReplayOutcome.JournalGap;
            }

            if (lastSequence == _lastSequence)
            {
                // Exactly current: resumable with nothing to send.
                return ReplayOutcome.Resumable;
            }

            var oldestRetained = _events.Count == 0 ? _lastSequence : _events.Peek().Sequence;

            // The client needs everything after its position, so the question is whether the very
            // next event is still retained. Comparing against the client's own position instead
            // would refuse a client sitting at zero while event one is still in the buffer — which
            // is every client that connected before anything happened.
            if (oldestRetained.Value > lastSequence.Value + 1)
            {
                return ReplayOutcome.JournalGap;
            }

            events = [.. _events.Where(candidate => candidate.Sequence > lastSequence)];
            return ReplayOutcome.Resumable;
        }
    }

    /// <summary>Every retained event, oldest first. For diagnostics and support bundles.</summary>
    /// <returns>The retained events.</returns>
    public IReadOnlyList<PhoneEvent> Retained()
    {
        lock (_gate)
        {
            return [.. _events];
        }
    }
}
