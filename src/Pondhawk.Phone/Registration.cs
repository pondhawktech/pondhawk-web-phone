// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Logging;

namespace Pondhawk.Phone;

/// <summary>The normalized state of an agent identity's registration.</summary>
public enum RegistrationState
{
    /// <summary>Not started.</summary>
    Stopped = 0,

    /// <summary>The provider is starting.</summary>
    Starting = 1,

    /// <summary>Started but not registered.</summary>
    Unregistered = 2,

    /// <summary>A registration attempt is in flight.</summary>
    Registering = 3,

    /// <summary>Registered.</summary>
    Registered = 4,

    /// <summary>Registered and refreshing before expiry.</summary>
    Refreshing = 5,

    /// <summary>A previous attempt failed and another is scheduled.</summary>
    Retrying = 6,

    /// <summary>An unregistration is in flight.</summary>
    Unregistering = 7,

    /// <summary>Registration failed and is not being retried.</summary>
    Failed = 8,

    /// <summary>The provider is stopping.</summary>
    Stopping = 9
}

/// <summary>
/// The state of one agent identity's registration, without secrets.
/// </summary>
/// <param name="AccountId">The identity this describes.</param>
/// <param name="State">The normalized state.</param>
/// <param name="Identity">
/// The account identity as it would be displayed — user and domain. Never a password, and never
/// an authorization header.
/// </param>
/// <param name="Timestamp">When this state was established.</param>
/// <param name="RetryAttempt">
/// The consecutive failed attempt count, where known. Providers own the retry loop (D-2), so
/// this is populated only when the underlying stack reports it.
/// </param>
/// <param name="NextRetryAt">When the next attempt is expected, where known.</param>
/// <param name="Failure">The normalized failure, when <see cref="State"/> is a failing state.</param>
public sealed record RegistrationSnapshot(
    AccountId AccountId,
    RegistrationState State,
    string Identity,
    DateTimeOffset Timestamp,
    int? RetryAttempt,
    DateTimeOffset? NextRetryAt,
    PhoneFailure? Failure);

/// <summary>
/// A request to register an agent identity.
/// </summary>
/// <remarks>
/// This type carries a secret and is therefore never included in a snapshot or an event. The phone
/// owns credentials; the app submits them once and never receives them back.
/// </remarks>
/// <param name="AccountId">The identity to register.</param>
/// <param name="UserName">The SIP user name.</param>
/// <param name="Domain">The SIP domain.</param>
/// <param name="Password">The credential, or a reference to one in platform credential storage.</param>
/// <param name="DisplayName">The display name presented to called parties.</param>
/// <param name="AuthorizationName">The authorization user name, when it differs from <paramref name="UserName"/>.</param>
public sealed record RegistrationRequest(
    AccountId AccountId,
    string UserName,
    string Domain,
    [property: Sensitive] string Password,
    string? DisplayName = null,
    string? AuthorizationName = null)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"RegistrationRequest {{ AccountId = {AccountId}, UserName = {UserName}, Domain = {Domain}, Password = *** }}";

    /// <summary>
    /// Where the PBX is: for WebRTC, its secure WebSocket, such as <c>wss://pbx.example.com:8089/ws</c>.
    /// <see langword="null"/> uses the provider's own setting.
    /// </summary>
    public Uri? Server { get; init; }

    /// <summary>
    /// Asked before each registration after the first: is this still the user's newest sign-in? When it says no, the
    /// phone unregisters and fails with <see cref="PhoneFailureReason.InUseElsewhere"/>, so that two computers do
    /// not take the extension from each other. When it cannot answer, the phone registers: an app server that is
    /// down must not stop the calls. <see langword="null"/> never asks.
    /// </summary>
    public Func<CancellationToken, Task<bool>>? IsCurrent { get; init; }
}

/// <summary>
/// How registration is kept alive.
/// </summary>
/// <remarks>
/// Configures the provider's retry loop rather than driving one from the runtime. Every real stack
/// retries internally, and two layers retrying the same registration would double the rate — see
/// D-2.
/// </remarks>
internal sealed record RegistrationPolicy
{
    /// <summary>How long a registration lasts before it is refreshed.</summary>
    public TimeSpan Expiry { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the provider should wait between failed attempts.</summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many times to retry before giving up. Zero means indefinitely.</summary>
    public int MaximumRetries { get; init; }
}
