// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// A provider's own identifier for a call.
/// </summary>
/// <remarks>
/// Opaque and string-backed because real stacks disagree completely about what a call is called:
/// an integer session, an object with a string identifier, or a 64-bit native handle. The runtime
/// stores it and hands it back; it must never parse it.
/// </remarks>
/// <param name="Value">The provider's identifier.</param>
internal readonly record struct ProviderCallId(string Value)
{
    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>
/// A token the runtime generates before dialling and the provider echoes on every event for the
/// resulting call.
/// </summary>
/// <remarks>
/// Removes the assumption that a provider can name a call synchronously, and closes the race in
/// which an event for a new call arrives before the caller has observed the identifier it was
/// given.
/// </remarks>
/// <param name="Value">The underlying value.</param>
internal readonly record struct CallToken(Guid Value)
{
    /// <summary>Creates a new unique token.</summary>
    /// <returns>A new <see cref="CallToken"/>.</returns>
    public static CallToken New() => new(Guid.NewGuid());

    /// <inheritdoc />
    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// A position in one provider instance's event stream.
/// </summary>
/// <remarks>
/// Monotonic per provider instance. A gap means the adapter dropped events under backpressure
/// rather than blocking the underlying stack's thread, and the runtime must treat its view of that
/// provider as suspect.
/// </remarks>
/// <param name="Value">The underlying value.</param>
internal readonly record struct ProviderEventSequence(long Value)
{
    /// <summary>Returns the next position.</summary>
    /// <returns>The following <see cref="ProviderEventSequence"/>.</returns>
    public ProviderEventSequence Next() => new(Value + 1);

    /// <inheritdoc />
    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Why an inbound call is being refused.</summary>
/// <remarks>
/// Distinct values because the two-line policy needs busy and temporarily-unavailable to be
/// different outcomes. The mapping to a protocol status code belongs inside the adapter.
/// </remarks>
internal enum RejectReason
{
    /// <summary>The user declined the call.</summary>
    Decline = 0,

    /// <summary>Every line is occupied.</summary>
    Busy = 1,

    /// <summary>The endpoint cannot take the call right now.</summary>
    TemporarilyUnavailable = 2,

    /// <summary>The offered media is not acceptable.</summary>
    NotAcceptableHere = 3
}

/// <summary>Which directions of a call's audio are muted.</summary>
/// <remarks>
/// Per-call and directional because that is what real stacks offer. The public API keeps a single
/// phone-wide mute; the runtime applies it to whichever call owns local audio.
/// </remarks>
[Flags]
internal enum MuteDirections
{
    /// <summary>Nothing is muted.</summary>
    None = 0,

    /// <summary>The far end cannot hear us.</summary>
    Outgoing = 1,

    /// <summary>We cannot hear the far end.</summary>
    Incoming = 2
}

/// <summary>How DTMF is carried.</summary>
[Flags]
internal enum DtmfTransports
{
    /// <summary>No transport.</summary>
    None = 0,

    /// <summary>Named telephone events (RFC 2833 / RFC 4733). Preferred.</summary>
    Rfc2833 = 1,

    /// <summary>Carried in SIP INFO requests.</summary>
    SipInfo = 2,

    /// <summary>Tones mixed into the audio stream.</summary>
    InBand = 4
}

/// <summary>A request to send one DTMF digit.</summary>
/// <remarks>
/// Expressed as a digit and a duration rather than as a press and a release. One real stack models
/// DTMF as start-signal and stop-signal; taking duration here confines that difference to a single
/// adapter instead of leaking a press/release model into the runtime.
/// </remarks>
/// <param name="Digit">The digit to send.</param>
/// <param name="Duration">How long to hold the tone, or <see langword="null"/> for the provider's default.</param>
/// <param name="Preferred">The transport to prefer, subject to what the provider supports.</param>
/// <param name="PlayLocalTone">Whether the user should hear the tone they sent.</param>
internal sealed record DtmfRequest(
    DtmfDigit Digit,
    TimeSpan? Duration = null,
    DtmfTransports Preferred = DtmfTransports.Rfc2833,
    bool PlayLocalTone = true);
