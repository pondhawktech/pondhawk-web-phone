// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Phone.Providers;

namespace Pondhawk.Phone.Simulation;

/// <summary>How the simulated telephony stack behaves.</summary>
internal sealed class SimulationOptions
{
    /// <summary>
    /// Whether locally requested operations confirm themselves.
    /// </summary>
    /// <remarks>
    /// On by default, because a real stack confirms a hold or an answer without anyone else's
    /// involvement. Anything the far end does — answering, hanging up, holding — is never
    /// automatic and must be driven through the controller, because in reality it is driven by a
    /// person.
    /// </remarks>
    public bool AutoConfirmLocalOperations { get; init; } = true;

    /// <summary>
    /// How long a locally requested operation takes to confirm.
    /// </summary>
    /// <remarks>
    /// Zero by default so tests need not advance a clock for ordinary flows. Tests that care about
    /// what happens <em>during</em> an operation set it and advance the clock deliberately.
    /// </remarks>
    public TimeSpan OperationDelay { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// How the simulated world behaves, when it is described rather than driven.
    /// </summary>
    /// <remarks>
    /// Null leaves the world entirely under interactive control, which is what the coordinator
    /// tests want. A scenario is for demos, QA scripts, and tests that care about the routine
    /// rather than the awkward moment.
    /// </remarks>
    public PhoneScenario? Scenario { get; init; }

    /// <summary>Whether the simulated PBX can record, as one with the recording service does. Off by default.</summary>
    public bool RecordsCalls { get; init; }

    /// <summary>What the simulated stack claims it can do.</summary>
    public ProviderCapabilities Capabilities { get; init; } = new()
    {
        Features = PhoneFeatureSets.RequiredBaseline | PhoneFeatures.Tls | PhoneFeatures.Srtp
                 | PhoneFeatures.AudioLevels,
        MaxConcurrentCalls = 2,
        ReportsRemoteHold = true,
        ReportsTransferProgress = true,
        OwnsRegistrationRetry = true,
        ReportsAudioDeviceChanges = true,
        SupportedDtmfTransports = DtmfTransports.Rfc2833 | DtmfTransports.SipInfo,
    };

    /// <summary>
    /// How often the simulated meter reports.
    /// </summary>
    /// <remarks>
    /// Twenty a second is what a meter wants. Faster is wasted on human eyes and slower looks
    /// broken; a test wanting neither can drive the clock instead.
    /// </remarks>
    public TimeSpan AudioLevelInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>The quality each call that connected reports when it ends. None by default.</summary>
    public CallQuality? Quality { get; init; }

    /// <summary>The devices the simulated stack starts with.</summary>
    public IReadOnlyList<AudioDevice> InitialDevices { get; init; } =
    [
        new AudioDevice("sim-mic-0", "Simulated Microphone", AudioDeviceKind.Input, true, true, EmptyProperties),
        new AudioDevice("sim-speaker-0", "Simulated Speaker", AudioDeviceKind.Output, true, true, EmptyProperties),
    ];

    private static readonly IReadOnlyDictionary<string, string> EmptyProperties =
        new Dictionary<string, string>(StringComparer.Ordinal);
}
