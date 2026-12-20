// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Core;

/// <summary>
/// The fixed set of call appearances and what is presented on each.
/// </summary>
/// <remarks>
/// Touched only from the coordinator's loop, so it is deliberately unsynchronized.
/// </remarks>
internal sealed class LineTable
{
    private readonly CallId?[] _lines;

    public LineTable(int lineCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lineCount, 1);
        _lines = new CallId?[lineCount];
    }

    /// <summary>How many appearances exist. Two in release 1.</summary>
    public int Count => _lines.Length;

    /// <summary>Line numbers, which are one-based.</summary>
    public IEnumerable<int> LineNumbers => Enumerable.Range(1, _lines.Length);

    /// <summary>The call presented on a line, if any.</summary>
    /// <param name="lineNumber">The one-based line number.</param>
    /// <returns>The call identifier, or <see langword="null"/> when the line is free.</returns>
    public CallId? CallOn(int lineNumber) => _lines[lineNumber - 1];

    /// <summary>Whether any line is genuinely free.</summary>
    /// <returns><see langword="true"/> when a line holds no call at all.</returns>
    public bool HasFreeLine() => Array.Exists(_lines, static call => call is null);

    /// <summary>
    /// Claims a line for a call.
    /// </summary>
    /// <remarks>
    /// Prefers a genuinely free line. Failing that, it reclaims a line still presenting a call
    /// that has already ended: a terminal call must never block a new
    /// one. The reclaimed call is reported so the caller can announce that it left the display
    /// early.
    /// </remarks>
    /// <param name="callId">The call to present.</param>
    /// <param name="isTerminal">Tells whether a currently presented call has ended.</param>
    /// <param name="lineNumber">The line claimed.</param>
    /// <param name="evicted">A terminal call displaced to make room, if any.</param>
    /// <returns><see langword="true"/> when a line was claimed.</returns>
    public bool TryClaim(CallId callId, Func<CallId, bool> isTerminal, out int lineNumber, out CallId? evicted)
    {
        ArgumentNullException.ThrowIfNull(isTerminal);

        evicted = null;

        for (var index = 0; index < _lines.Length; index++)
        {
            if (_lines[index] is null)
            {
                _lines[index] = callId;
                lineNumber = index + 1;
                return true;
            }
        }

        for (var index = 0; index < _lines.Length; index++)
        {
            var occupant = _lines[index];
            if (occupant is not null && isTerminal(occupant.Value))
            {
                evicted = occupant;
                _lines[index] = callId;
                lineNumber = index + 1;
                return true;
            }
        }

        lineNumber = 0;
        return false;
    }

    /// <summary>Frees whichever line presents a call, if any does.</summary>
    /// <param name="callId">The call to remove.</param>
    /// <returns>The line freed, or <see langword="null"/> when the call held none.</returns>
    public int? Release(CallId callId)
    {
        for (var index = 0; index < _lines.Length; index++)
        {
            if (_lines[index] == callId)
            {
                _lines[index] = null;
                return index + 1;
            }
        }

        return null;
    }

    /// <summary>Projects the appearances into immutable snapshots.</summary>
    /// <param name="lookup">Resolves a call identifier to its current state.</param>
    /// <returns>One snapshot per appearance, in line order.</returns>
    public IReadOnlyList<PhoneLineSnapshot> ToSnapshots(Func<CallId, CallEntry?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        var snapshots = new PhoneLineSnapshot[_lines.Length];

        for (var index = 0; index < _lines.Length; index++)
        {
            var lineNumber = index + 1;
            var callId = _lines[index];
            var call = callId is null ? null : lookup(callId.Value);

            snapshots[index] = new PhoneLineSnapshot(
                lineNumber,
                callId,
                StateOf(call),
                call?.OwnsLocalAudio ?? false);
        }

        return snapshots;
    }

    private static LineState StateOf(CallEntry? call) => call switch
    {
        null => LineState.Idle,
        { IsTerminal: true } => LineState.Clearing,
        { State: CallState.IncomingRinging } => LineState.Ringing,
        { HoldState: not HoldState.None } => LineState.Held,
        _ => LineState.Active,
    };
}
