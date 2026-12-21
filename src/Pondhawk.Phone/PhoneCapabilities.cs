// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>
/// Discrete features a provider may or may not offer. Startup fails fast when the configured
/// provider lacks a feature the product requires.
/// </summary>
[Flags]
internal enum PhoneFeatures
{
    /// <summary>No features.</summary>
    None = 0,

    /// <summary>SIP account registration.</summary>
    Registration = 1 << 0,

    /// <summary>Accepting inbound calls.</summary>
    IncomingCalls = 1 << 1,

    /// <summary>Placing outbound calls.</summary>
    OutgoingCalls = 1 << 2,

    /// <summary>More than one simultaneous call.</summary>
    MultipleCalls = 1 << 3,

    /// <summary>Placing a call on hold and resuming it.</summary>
    Hold = 1 << 4,

    /// <summary>Muting the local microphone.</summary>
    Mute = 1 << 5,

    /// <summary>Sending DTMF.</summary>
    Dtmf = 1 << 6,

    /// <summary>Blind transfer.</summary>
    BlindTransfer = 1 << 7,

    /// <summary>Attended transfer.</summary>
    AttendedTransfer = 1 << 8,

    /// <summary>Selecting the microphone.</summary>
    InputDeviceSelection = 1 << 9,

    /// <summary>Selecting the speaker.</summary>
    OutputDeviceSelection = 1 << 10,

    /// <summary>Selecting a ring device distinct from the call speaker.</summary>
    RingDeviceSelection = 1 << 11,

    /// <summary>SIP over TLS.</summary>
    Tls = 1 << 12,

    /// <summary>Secure RTP.</summary>
    Srtp = 1 << 13,

    /// <summary>The Opus codec.</summary>
    Opus = 1 << 14,

    /// <summary>Reporting microphone and speaker levels, for a meter.</summary>
    AudioLevels = 1 << 15
}

/// <summary>
/// The baseline every provider must satisfy for release 1. Ring-device
/// selection is excluded: it is required only where the media backend supports it, and neither
/// commercial fallback provider offers it.
/// </summary>
internal static class PhoneFeatureSets
{
    /// <summary>Features without which the phone refuses to start.</summary>
    public const PhoneFeatures RequiredBaseline =
        PhoneFeatures.Registration |
        PhoneFeatures.IncomingCalls |
        PhoneFeatures.OutgoingCalls |
        PhoneFeatures.MultipleCalls |
        PhoneFeatures.Hold |
        PhoneFeatures.Mute |
        PhoneFeatures.Dtmf |
        PhoneFeatures.BlindTransfer |
        PhoneFeatures.AttendedTransfer |
        PhoneFeatures.InputDeviceSelection |
        PhoneFeatures.OutputDeviceSelection;
}
