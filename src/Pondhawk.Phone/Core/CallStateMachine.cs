// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Core;

/// <summary>
/// The legal call transitions, in one place.
/// </summary>
/// <remarks>
/// Provider events are untrusted input. A stack under load, mid-failure, or simply buggy will
/// deliver duplicates, arrivals out of order, and transitions that make no sense. Validating
/// centrally means a bad event is discarded and logged rather than corrupting state that a person
/// is relying on to know whether they are talking to a customer.
/// </remarks>
internal static class CallStateMachine
{
    private static readonly Dictionary<CallState, CallState[]> Allowed = new()
    {
        [CallState.Created] =
        [
            CallState.IncomingRinging, CallState.OutgoingDialing,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.IncomingRinging] =
        [
            CallState.EarlyMedia, CallState.Connecting,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.OutgoingDialing] =
        [
            CallState.OutgoingRinging, CallState.EarlyMedia, CallState.Connecting,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.OutgoingRinging] =
        [
            CallState.EarlyMedia, CallState.Connecting,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.EarlyMedia] =
        [
            CallState.Connecting, CallState.Connected,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.Connecting] =
        [
            CallState.Connected,
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.Connected] =
        [
            CallState.Disconnecting, CallState.Disconnected, CallState.Failed,
        ],
        [CallState.Disconnecting] =
        [
            CallState.Disconnected, CallState.Failed,
        ],

        // Terminal.
        [CallState.Disconnected] = [],
        [CallState.Failed] = [],
    };

    /// <summary>Whether a state is terminal.</summary>
    /// <param name="state">The state to test.</param>
    /// <returns><see langword="true"/> when no transition out of it exists.</returns>
    public static bool IsTerminal(CallState state) =>
        state is CallState.Disconnected or CallState.Failed;

    /// <summary>Whether a call in this state has been answered and is carrying a conversation.</summary>
    /// <param name="state">The state to test.</param>
    /// <returns><see langword="true"/> when the call is established.</returns>
    public static bool IsEstablished(CallState state) => state == CallState.Connected;

    /// <summary>Whether a call in this state is alerting and could be answered.</summary>
    /// <param name="state">The state to test.</param>
    /// <returns><see langword="true"/> when the call is ringing locally.</returns>
    public static bool IsAlerting(CallState state) => state == CallState.IncomingRinging;

    /// <summary>Whether a transition is legal.</summary>
    /// <param name="from">The current state.</param>
    /// <param name="to">The proposed state.</param>
    /// <returns><see langword="true"/> when the transition may be applied.</returns>
    /// <remarks>
    /// A transition to the state a call is already in is legal and is a no-op. Providers repeat
    /// themselves, and treating a repeat as a violation would fill the log with noise that hides
    /// the real ones.
    /// </remarks>
    public static bool CanTransition(CallState from, CallState to) =>
        from == to || (Allowed.TryGetValue(from, out var targets) && Array.IndexOf(targets, to) >= 0);

    /// <summary>Every state a call may legally move to next.</summary>
    /// <param name="from">The current state.</param>
    /// <returns>The legal next states, empty when terminal.</returns>
    public static IReadOnlyList<CallState> LegalTransitionsFrom(CallState from) =>
        Allowed.TryGetValue(from, out var targets) ? targets : [];
}
