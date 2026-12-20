// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone;

/// <summary>What an audio device is used for.</summary>
public enum AudioDeviceKind
{
    /// <summary>A microphone.</summary>
    Input = 0,

    /// <summary>A speaker or headset used for call audio.</summary>
    Output = 1,

    /// <summary>A speaker used for ring tones, where the provider supports a distinct one.</summary>
    RingOutput = 2
}

/// <summary>
/// A normalized audio device.
/// </summary>
/// <param name="Id">
/// A provider-opaque identifier. Adapters derive this from the most stable thing the underlying
/// stack exposes; several stacks address devices only by array index, which is <em>not</em> stable
/// across unplug and replug. Treat persistence of this value as best-effort.
/// </param>
/// <param name="DisplayName">A name suitable for presentation to a user.</param>
/// <param name="Kind">What the device is used for.</param>
/// <param name="IsDefault">Whether the platform considers this the default device of its kind.</param>
/// <param name="IsAvailable">Whether the device is currently present and usable.</param>
/// <param name="ProviderProperties">Provider-specific detail, for diagnostics only.</param>
public sealed record AudioDevice(
    string Id,
    string DisplayName,
    AudioDeviceKind Kind,
    bool IsDefault,
    bool IsAvailable,
    IReadOnlyDictionary<string, string> ProviderProperties)
{
    /// <summary>Compares by content, including the provider properties.</summary>
    /// <param name="other">The device to compare with.</param>
    /// <returns><see langword="true"/> when both describe the same device.</returns>
    public bool Equals(AudioDevice? other) =>
        other is not null
        && string.Equals(Id, other.Id, StringComparison.Ordinal)
        && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal)
        && Kind == other.Kind
        && IsDefault == other.IsDefault
        && IsAvailable == other.IsAvailable
        && StructuralEquality.DictionaryEquals(ProviderProperties, other.ProviderProperties);

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(
            Id,
            DisplayName,
            Kind,
            IsDefault,
            IsAvailable,
            StructuralEquality.DictionaryHashCode(ProviderProperties));
}

/// <summary>
/// A request to select audio devices. A <see langword="null"/> member leaves that selection
/// unchanged.
/// </summary>
/// <param name="InputDeviceId">The microphone to use, or <see langword="null"/> to leave unchanged.</param>
/// <param name="OutputDeviceId">The call speaker to use, or <see langword="null"/> to leave unchanged.</param>
/// <param name="RingDeviceId">
/// The ring speaker to use, or <see langword="null"/> to leave unchanged. Rejected when the
/// provider does not advertise <see cref="PhoneFeatures.RingDeviceSelection"/>.
/// </param>
public sealed record AudioDeviceSelection(
    string? InputDeviceId = null,
    string? OutputDeviceId = null,
    string? RingDeviceId = null);

/// <summary>The devices currently in effect, as reported by the phone.</summary>
/// <param name="InputDevice">The effective microphone, if any.</param>
/// <param name="OutputDevice">The effective call speaker, if any.</param>
/// <param name="RingDevice">The effective ring speaker, if the provider supports a distinct one.</param>
public sealed record EffectiveAudioDevices(
    AudioDevice? InputDevice,
    AudioDevice? OutputDevice,
    AudioDevice? RingDevice);

/// <summary>How long a DTMF tone is held.</summary>
/// <remarks>
/// <para>
/// A duration is optional everywhere it appears. Omitting it leaves the choice to the provider,
/// which is what happened before the duration could be expressed at all — so these values are here
/// to be reached for deliberately, not to be applied behind a caller's back.
/// </para>
/// <para>
/// The bounds are the ones a far end will actually honour. RFC 4733 puts the floor at 40ms because
/// a shorter tone is not reliably detected; the ceiling is a guard against a caller holding a tone
/// open indefinitely, which no signalling need requires.
/// </para>
/// </remarks>
public static class DtmfTone
{
    /// <summary>The conventional tone length, and what most stacks choose when left to themselves.</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMilliseconds(100);

    /// <summary>The shortest tone a far end can be expected to detect.</summary>
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMilliseconds(40);

    /// <summary>The longest tone the runtime will carry.</summary>
    public static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(5);

    /// <summary>Whether a duration is one the runtime will accept.</summary>
    /// <param name="duration">The duration to check, or <see langword="null"/> to defer to the provider.</param>
    /// <returns><see langword="true"/> when the duration is absent or within range.</returns>
    public static bool IsValid(TimeSpan? duration) =>
        duration is not { } value || (value >= MinimumDuration && value <= MaximumDuration);
}

/// <summary>A DTMF digit. Includes the A–D tones and hook flash, which real stacks emit.</summary>
public enum DtmfDigit
{
    /// <summary>The digit 0.</summary>
    D0 = 0,

    /// <summary>The digit 1.</summary>
    D1 = 1,

    /// <summary>The digit 2.</summary>
    D2 = 2,

    /// <summary>The digit 3.</summary>
    D3 = 3,

    /// <summary>The digit 4.</summary>
    D4 = 4,

    /// <summary>The digit 5.</summary>
    D5 = 5,

    /// <summary>The digit 6.</summary>
    D6 = 6,

    /// <summary>The digit 7.</summary>
    D7 = 7,

    /// <summary>The digit 8.</summary>
    D8 = 8,

    /// <summary>The digit 9.</summary>
    D9 = 9,

    /// <summary>The star key.</summary>
    Star = 10,

    /// <summary>The hash key.</summary>
    Hash = 11,

    /// <summary>The A tone.</summary>
    A = 12,

    /// <summary>The B tone.</summary>
    B = 13,

    /// <summary>The C tone.</summary>
    C = 14,

    /// <summary>The D tone.</summary>
    D = 15,

    /// <summary>Hook flash.</summary>
    Flash = 16
}

/// <summary>How loud the microphone and speaker are at one instant.</summary>
/// <remarks>
/// <para>
/// A meter, and nothing more. This is not part of the phone's state: it carries no sequence, it is
/// never journaled, and a dropped sample is a frame a meter did not draw (D-5).
/// </para>
/// <para>
/// Both values are normalized peaks, so an app can draw them without knowing anything about the
/// audio stack underneath. Silence is zero and clipping is one.
/// </para>
/// </remarks>
/// <param name="Input">The microphone level, from 0 to 1.</param>
/// <param name="Output">The speaker level, from 0 to 1.</param>
public readonly record struct AudioLevels(double Input, double Output)
{
    /// <summary>Nothing audible in either direction.</summary>
    public static AudioLevels Silent => new(0, 0);

    /// <summary>Whether either direction is carrying anything a person would hear.</summary>
    /// <remarks>
    /// The threshold is deliberately low. The question an app asks is "is this microphone picking
    /// anything up at all", not "is this loud enough".
    /// </remarks>
    public bool IsAudible => Input > 0.01 || Output > 0.01;

    /// <summary>Clamps a pair of raw measurements into the range this type promises.</summary>
    /// <param name="input">The microphone level.</param>
    /// <param name="output">The speaker level.</param>
    /// <returns>The levels, clamped.</returns>
    /// <remarks>
    /// An adapter converting from decibels or from a stack's own scale can be off by a rounding
    /// error at the ends. An app drawing a bar from a value slightly over one draws it outside its
    /// own control, so the clamping belongs here rather than in every consumer.
    /// </remarks>
    public static AudioLevels Clamped(double input, double output) =>
        new(Math.Clamp(input, 0, 1), Math.Clamp(output, 0, 1));
}
