// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>What to do with a call arriving when every line is occupied.</summary>
public enum ThirdCallPolicy
{
    /// <summary>Reject with busy semantics, letting upstream routing place the call elsewhere.</summary>
    RejectBusy = 0,

    /// <summary>Do nothing and let the provider or network time the call out.</summary>
    IgnoreAndLetProviderTimeout = 1,

    /// <summary>Reject as temporarily unavailable.</summary>
    RejectTemporarilyUnavailable = 2
}

/// <summary>
/// Product policy for line allocation. Owned by the runtime, never by a provider.
/// </summary>
public sealed record TwoLinePolicy
{
    /// <summary>How many simultaneous calls are permitted. Two in release 1.</summary>
    public int MaximumCalls { get; init; } = 2;

    /// <summary>Whether answering or dialling a second call automatically holds the first.</summary>
    public bool AutoHoldWhenAnsweringSecondCall { get; init; } = true;

    /// <summary>Whether switching lines automatically holds the call being left.</summary>
    public bool AutoHoldWhenSwitchingCalls { get; init; } = true;

    /// <summary>What to do with a call arriving when every line is occupied.</summary>
    public ThirdCallPolicy ThirdCallPolicy { get; init; } = ThirdCallPolicy.RejectBusy;

    /// <summary>
    /// How long a terminated call stays on its line before the line clears. A terminal call must
    /// never block a new one.
    /// </summary>
    public TimeSpan TerminalCallRetention { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>A request to place a call.</summary>
/// <param name="Destination">The number, extension or address to dial.</param>
/// <param name="AccountId">The identity to dial from.</param>
public sealed record DialRequest(string Destination, AccountId AccountId);
