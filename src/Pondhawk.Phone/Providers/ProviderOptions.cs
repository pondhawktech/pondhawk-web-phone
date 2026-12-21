// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Logging;

namespace Pondhawk.Phone.Providers;

/// <summary>Which SIP transport to use.</summary>
internal enum SipTransport
{
    /// <summary>UDP.</summary>
    Udp = 0,

    /// <summary>TCP.</summary>
    Tcp = 1,

    /// <summary>TLS.</summary>
    Tls = 2
}

/// <summary>How strongly media encryption is required.</summary>
internal enum SrtpPolicy
{
    /// <summary>Never used.</summary>
    Disabled = 0,

    /// <summary>Offered, but a call proceeds without it.</summary>
    Preferred = 1,

    /// <summary>A call that cannot negotiate it fails.</summary>
    Required = 2
}

/// <summary>How to start a provider.</summary>
/// <remarks>
/// Business-level configuration only. Nothing here exposes a stack object, and nothing here is a
/// secret; credentials arrive with a registration request instead.
/// </remarks>
internal sealed record ProviderStartOptions
{
    /// <summary>The transport to use for signalling.</summary>
    public SipTransport Transport { get; init; } = SipTransport.Udp;

    /// <summary>The local port to bind, or zero to let the provider choose.</summary>
    public int LocalPort { get; init; }

    /// <summary>
    /// Whether server certificates are validated. Disabling this is a development-only affordance
    /// and must never be reachable in a production configuration.
    /// </summary>
    public bool ValidateCertificates { get; init; } = true;

    /// <summary>A directory of additional trust roots, when the deployment requires them.</summary>
    public string? TrustRootPath { get; init; }

    /// <summary>How strongly media encryption is required.</summary>
    public SrtpPolicy Srtp { get; init; } = SrtpPolicy.Preferred;

    /// <summary>The user agent string to present.</summary>
    public string? UserAgent { get; init; }

    /// <summary>
    /// The most calls the provider should be prepared to carry. Providers that fix this when the
    /// engine is created read it here.
    /// </summary>
    public int MaxConcurrentCalls { get; init; } = 2;

    /// <summary>Provider-specific settings that have no normalized equivalent.</summary>
    public IReadOnlyDictionary<string, string> ProviderSettings { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Compares by content, including the provider settings.</summary>
    /// <param name="other">The options to compare with.</param>
    /// <returns><see langword="true"/> when both describe the same startup.</returns>
    public bool Equals(ProviderStartOptions? other) =>
        other is not null
        && Transport == other.Transport
        && LocalPort == other.LocalPort
        && ValidateCertificates == other.ValidateCertificates
        && string.Equals(TrustRootPath, other.TrustRootPath, StringComparison.Ordinal)
        && Srtp == other.Srtp
        && string.Equals(UserAgent, other.UserAgent, StringComparison.Ordinal)
        && MaxConcurrentCalls == other.MaxConcurrentCalls
        && StructuralEquality.DictionaryEquals(ProviderSettings, other.ProviderSettings);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(
        Transport,
        LocalPort,
        ValidateCertificates,
        TrustRootPath,
        Srtp,
        UserAgent,
        MaxConcurrentCalls,
        StructuralEquality.DictionaryHashCode(ProviderSettings));
}

/// <summary>The details needed to register one agent identity.</summary>
/// <remarks>
/// <see cref="RetryInterval"/> and <see cref="MaximumRetries"/> configure the provider's own retry
/// loop rather than driving one from the runtime. Most real stacks retry internally, and two
/// layers retrying the same registration would double the rate. See D-2.
/// </remarks>
internal sealed record ProviderRegistrationOptions
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"ProviderRegistrationOptions {{ UserName = {UserName}, Domain = {Domain}, ServerAddress = {ServerAddress}, Password = *** }}";

    /// <summary>The SIP user name.</summary>
    public required string UserName { get; init; }

    /// <summary>The SIP domain.</summary>
    public required string Domain { get; init; }

    /// <summary>
    /// The registrar to use, when it differs from the domain. For WebRTC, the PBX's secure WebSocket.
    /// </summary>
    public string? ServerAddress { get; init; }

    /// <summary>The registrar port, or zero for the default.</summary>
    public int ServerPort { get; init; }

    /// <summary>The authorization user name, when it differs from the user name.</summary>
    public string? AuthorizationName { get; init; }

    /// <summary>The credential.</summary>
    [Sensitive]
    public required string Password { get; init; }

    /// <summary>The display name presented to called parties.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// Asked before each registration after the first. See <see cref="RegistrationRequest.IsCurrent"/>.
    /// </summary>
    public Func<CancellationToken, Task<bool>>? IsCurrent { get; init; }

    /// <summary>How long a registration should last before it is refreshed.</summary>
    public TimeSpan Expiry { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the provider should wait between failed attempts.</summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many times the provider should retry before giving up. Zero means indefinitely.</summary>
    public int MaximumRetries { get; init; }
}
