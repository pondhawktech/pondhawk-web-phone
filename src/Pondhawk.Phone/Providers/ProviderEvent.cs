// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

namespace Pondhawk.Phone.Providers;

/// <summary>
/// Something a provider reports has happened.
/// </summary>
/// <remarks>
/// Treated as untrusted input. Duplicates, out-of-order arrivals and events naming calls the
/// runtime has never heard of must all be survivable; the runtime validates and normalizes rather
/// than assuming a well-behaved stack.
/// </remarks>
internal abstract record ProviderEvent
{
    /// <summary>This event's position in the provider instance's stream.</summary>
    /// <remarks>
    /// Stamped by the adapter as the event is written to its channel, which is the only place that
    /// can guarantee the ordering the runtime relies on.
    /// </remarks>
    public ProviderEventSequence Sequence { get; init; }

    /// <summary>When the event occurred.</summary>
    /// <remarks>Stamped by the adapter alongside <see cref="Sequence"/>.</remarks>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>The call this concerns, when it concerns one.</summary>
    public ProviderCallId? CallId { get; init; }

    /// <summary>
    /// The token supplied when the call was placed, echoed so an event can be matched to a dial
    /// request that has not yet returned.
    /// </summary>
    public CallToken? Token { get; init; }

    /// <summary>
    /// Provider-specific detail retained for support. Never read for control flow.
    /// </summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>The provider finished starting.</summary>
internal sealed record ProviderStartedEvent : ProviderEvent;

/// <summary>The provider stopped.</summary>
/// <param name="Failure">Why it stopped, when it stopped abnormally.</param>
internal sealed record ProviderStoppedEvent(PhoneFailure? Failure) : ProviderEvent;

/// <summary>A registration changed state.</summary>
/// <param name="AccountId">The identity concerned.</param>
/// <param name="State">The new normalized state.</param>
/// <param name="RetryAttempt">The consecutive failure count, where the provider reports it.</param>
/// <param name="NextRetryAt">When the next attempt is due, where the provider reports it.</param>
/// <param name="Failure">The normalized failure, when the state is a failing one.</param>
internal sealed record RegistrationStateChangedEvent(
    AccountId AccountId,
    RegistrationState State,
    int? RetryAttempt,
    DateTimeOffset? NextRetryAt,
    PhoneFailure? Failure) : ProviderEvent;

/// <summary>An inbound call arrived.</summary>
/// <param name="AccountId">The identity it arrived on.</param>
/// <param name="RemoteParty">Who is calling.</param>
internal sealed record IncomingCallEvent(AccountId AccountId, RemoteParty RemoteParty) : ProviderEvent
{
    /// <summary>The PBX's id for a recording of this call, when it sent one.</summary>
    public string? RecordingId { get; init; }
}

/// <summary>The PBX said whether it records a call.</summary>
/// <param name="State">What is true now.</param>
/// <param name="RecordingId">The id of the recording. It can change after a transfer.</param>
/// <param name="Failure">Why a request was refused, or why recording is not possible.</param>
internal sealed record CallRecordingChangedEvent(
    RecordingState State,
    string? RecordingId,
    PhoneFailure? Failure) : ProviderEvent;

/// <summary>A call moved through its lifecycle.</summary>
/// <param name="State">The new state.</param>
/// <param name="RemoteParty">The far end, when the provider revised it.</param>
internal sealed record CallStateChangedEvent(CallState State, RemoteParty? RemoteParty) : ProviderEvent;

/// <summary>A call's hold status changed, at either end.</summary>
/// <param name="HoldState">Which parties now hold the call.</param>
internal sealed record CallHoldStateChangedEvent(HoldState HoldState) : ProviderEvent;

/// <summary>A call reached a terminal state.</summary>
/// <param name="Disposition">How it ended.</param>
/// <param name="Failure">The normalized failure, when it ended abnormally.</param>
/// <param name="Quality">How well its audio travelled, when it was connected and the provider measures it.</param>
internal sealed record CallTerminatedEvent(CallDisposition Disposition, PhoneFailure? Failure, CallQuality? Quality = null) : ProviderEvent;

/// <summary>How far a transfer has progressed.</summary>
/// <remarks>
/// Providers report what they know. The intermediate values are optional enrichment: one surveyed
/// stack reports all five and another effectively reports two, so no workflow transition may
/// depend on <see cref="Trying"/> or <see cref="Ringing"/> arriving.
/// </remarks>
internal enum TransferProgress
{
    /// <summary>The far end accepted the transfer request.</summary>
    Accepted = 0,

    /// <summary>The transfer is being attempted.</summary>
    Trying = 1,

    /// <summary>The transfer destination is alerting.</summary>
    Ringing = 2,

    /// <summary>The transfer completed.</summary>
    Succeeded = 3,

    /// <summary>The transfer failed.</summary>
    Failed = 4
}

/// <summary>A transfer progressed.</summary>
/// <param name="Progress">How far it has got.</param>
/// <param name="Failure">The normalized failure, when it failed.</param>
internal sealed record TransferProgressEvent(TransferProgress Progress, PhoneFailure? Failure) : ProviderEvent;

/// <summary>
/// The set of audio devices changed. Emitted only by providers that advertise
/// <see cref="ProviderCapabilities.ReportsAudioDeviceChanges"/>.
/// </summary>
/// <param name="Devices">The devices now available.</param>
internal sealed record ProviderAudioDevicesChangedEvent(IReadOnlyList<AudioDevice> Devices) : ProviderEvent;

/// <summary>The devices actually in use changed.</summary>
/// <param name="Selection">What is now selected.</param>
/// <param name="Failure">Set when this was a forced fallback rather than a selection.</param>
internal sealed record ProviderAudioRouteChangedEvent(
    AudioDeviceSelection Selection,
    PhoneFailure? Failure) : ProviderEvent;

/// <summary>How well a provider is working.</summary>
internal enum ProviderHealth
{
    /// <summary>Working normally.</summary>
    Healthy = 0,

    /// <summary>Working, but something is wrong.</summary>
    Degraded = 1,

    /// <summary>Not working.</summary>
    Faulted = 2
}

/// <summary>The provider's health changed.</summary>
/// <param name="Health">The new health.</param>
/// <param name="Failure">What is wrong, when something is.</param>
internal sealed record ProviderHealthChangedEvent(ProviderHealth Health, PhoneFailure? Failure) : ProviderEvent;

/// <summary>Detail worth journalling that does not itself change state.</summary>
/// <param name="Category">What the detail is about.</param>
/// <param name="Message">The detail. Never contains credentials.</param>
internal sealed record ProviderDiagnosticEvent(string Category, string Message) : ProviderEvent;
