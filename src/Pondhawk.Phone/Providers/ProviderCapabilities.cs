// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// What a provider can actually do.
/// </summary>
/// <remarks>
/// A record rather than a bare flags enum because the important differences between real stacks
/// are not all boolean features. One fixes its concurrent-call ceiling when the engine is created;
/// none of the surveyed commercial stacks notifies on device change or offers a distinct ring
/// device. The runtime must branch on those facts at startup, so they are stated here rather than
/// discovered at runtime.
/// </remarks>
internal sealed record ProviderCapabilities
{
    /// <summary>The discrete features this provider offers.</summary>
    public required PhoneFeatures Features { get; init; }

    /// <summary>
    /// The most calls this provider will carry at once. Startup fails when this is below the
    /// configured line count.
    /// </summary>
    public required int MaxConcurrentCalls { get; init; }

    /// <summary>
    /// Whether the provider reports that the far end placed a call on hold. When false, the
    /// runtime can never populate <see cref="HoldState.RemoteHeld"/> for this provider.
    /// </summary>
    public bool ReportsRemoteHold { get; init; }

    /// <summary>
    /// Whether the provider reports intermediate transfer progress. When false, the runtime sees
    /// only success or failure and must not gate a workflow transition on anything finer.
    /// </summary>
    public bool ReportsTransferProgress { get; init; }

    /// <summary>
    /// Whether the provider owns the registration retry loop. When true the runtime configures
    /// retry and does not drive it, and retry attempt and next-retry time are populated from the
    /// provider. See D-2.
    /// </summary>
    public bool OwnsRegistrationRetry { get; init; }

    /// <summary>
    /// Whether the provider pushes audio-device changes. When false the phone polls for them, since
    /// the device-change events the product promises have to come from somewhere.
    /// </summary>
    public bool ReportsAudioDeviceChanges { get; init; }

    /// <summary>How this provider can carry DTMF.</summary>
    public DtmfTransports SupportedDtmfTransports { get; init; } = DtmfTransports.Rfc2833;

    /// <summary>Determines whether every requested feature is present.</summary>
    /// <param name="required">The features to check for.</param>
    /// <returns><see langword="true"/> when all of them are supported.</returns>
    public bool Supports(PhoneFeatures required) => (Features & required) == required;

    /// <summary>Returns the requested features this provider lacks.</summary>
    /// <param name="required">The features to check for.</param>
    /// <returns>The missing features, or <see cref="PhoneFeatures.None"/> when none are missing.</returns>
    public PhoneFeatures MissingFrom(PhoneFeatures required) => required & ~Features;
}
