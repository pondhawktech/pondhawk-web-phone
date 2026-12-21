// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// Audio device enumeration and selection, where a provider offers it.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately separate from <see cref="IPhoneProvider"/>. Real stacks have nothing in common
/// here: one selects devices globally on its engine, another binds a specific device object into a
/// specific call's media graph, a third moves a local participant between conversations. No single
/// primitive covers those, so the runtime states intent — which call owns local audio — and each
/// adapter reaches that state its own way.
/// </para>
/// <para>
/// Device change notification is <em>not</em> part of this interface. None of the surveyed
/// commercial stacks pushes it, so the phone polls and synthesizes the change events the product
/// promises. A provider that genuinely pushes changes advertises
/// <see cref="ProviderCapabilities.ReportsAudioDeviceChanges"/> and emits
/// <see cref="ProviderAudioDevicesChangedEvent"/> instead.
/// </para>
/// </remarks>
internal interface IAudioDeviceProvider
{
    /// <summary>Lists the devices this provider can see.</summary>
    /// <param name="cancellationToken">Abandons the request.</param>
    /// <returns>The available devices.</returns>
    Task<IReadOnlyList<AudioDevice>> GetDevicesAsync(CancellationToken cancellationToken);

    /// <summary>Selects devices.</summary>
    /// <param name="selection">The devices to use. Null members leave that selection unchanged.</param>
    /// <param name="cancellationToken">Abandons the submission.</param>
    /// <returns>Whether the provider accepted the request.</returns>
    Task<ProviderOperationResult> SelectDevicesAsync(
        AudioDeviceSelection selection,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reports what is actually in use, which may differ from what was selected if a device
    /// disappeared and the provider fell back.
    /// </summary>
    /// <param name="cancellationToken">Abandons the request.</param>
    /// <returns>The devices in effect.</returns>
    Task<EffectiveAudioDevices> GetEffectiveDevicesAsync(CancellationToken cancellationToken);
}
