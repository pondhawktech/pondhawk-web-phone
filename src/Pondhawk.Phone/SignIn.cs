// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Pondhawk.Logging;

namespace Pondhawk.Phone;

/// <summary>
/// The phone login of the user who is signed in to the app, as the app's server gives it.
/// </summary>
/// <param name="Server">The PBX's secure WebSocket, such as <c>wss://pbx.example.com:8089/ws</c>.</param>
/// <param name="UserName">The extension.</param>
/// <param name="Domain">The SIP domain.</param>
/// <param name="Password">The extension's password.</param>
/// <param name="DisplayName">The name other phones show.</param>
/// <param name="AuthorizationName">The authorization user name, when it differs from <paramref name="UserName"/>.</param>
/// <param name="SignInId">
/// Which sign-in of the user this is, so that the app's server can tell the newest one. The phone only passes it back.
/// </param>
public sealed record PhoneLogin(
    Uri Server,
    string UserName,
    string Domain,
    [property: Sensitive] string Password,
    string? DisplayName = null,
    string? AuthorizationName = null,
    string? SignInId = null);

/// <summary>
/// Where the phone gets its login: usually the app's server, which keeps one extension per agent.
/// </summary>
public interface IPhoneLoginSource
{
    /// <summary>The signed-in user's login, or <see langword="null"/> when they have no phone.</summary>
    Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="login"/> belongs to the user's newest sign-in. Asked before each registration after the
    /// first. Throw when the answer is not known: the phone then goes on registering.
    /// </summary>
    Task<bool> IsCurrentAsync(PhoneLogin login, CancellationToken cancellationToken);
}

/// <summary>
/// Registers the phone with the login an <see cref="IPhoneLoginSource"/> gives, and keeps it registered: when the PBX
/// refuses the login, it asks for the login once more, in case it changed. Refused again, it stops, because the PBX
/// blocks an address that keeps trying a refused login.
/// </summary>
public sealed class PhoneSignIn : IDisposable
{
    private readonly IPhoneClient _phone;
    private readonly IPhoneLoginSource _source;
    private readonly AccountId _accountId;
    private readonly Lock _gate = new();
    private PhoneLogin? _login;
    private bool _askedAgain;
    private bool _active;

    /// <summary>Creates a sign-in for one identity of <paramref name="phone"/>.</summary>
    public PhoneSignIn(IPhoneClient phone, IPhoneLoginSource source, AccountId? accountId = null)
    {
        _phone = phone ?? throw new ArgumentNullException(nameof(phone));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _accountId = accountId ?? AccountId.Primary;
    }

    /// <summary>Gets the login and registers. Call it again to start over, for example after another sign-in.</summary>
    public async Task<CommandResult> StartAsync(CancellationToken cancellationToken = default)
    {
        var login = await _source.GetLoginAsync(cancellationToken).ConfigureAwait(false);

        if (login is null)
        {
            return CommandResult.Rejected(
                CommandId.New(),
                PhoneFailure.Create(PhoneFailureReason.NotFound, "This user has no phone."));
        }

        lock (_gate)
        {
            if (!_active)
            {
                _phone.SnapshotChanged += OnSnapshot;
                _active = true;
            }

            _login = login;
            _askedAgain = false;
        }

        return await RegisterAsync(login, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Unregisters, and stops keeping the phone registered.</summary>
    public Task<CommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Detach();
        return _phone.UnregisterAsync(_accountId, cancellationToken);
    }

    /// <summary>Stops keeping the phone registered, without unregistering.</summary>
    public void Dispose() => Detach();

    private Task<CommandResult> RegisterAsync(PhoneLogin login, CancellationToken cancellationToken) =>
        _phone.RegisterAsync(
            new RegistrationRequest(
                _accountId, login.UserName, login.Domain, login.Password, login.DisplayName, login.AuthorizationName)
            {
                Server = login.Server,
                IsCurrent = token => _source.IsCurrentAsync(login, token),
            },
            cancellationToken);

    private void OnSnapshot(object? sender, PhoneSnapshot snapshot)
    {
        var registration = snapshot.Registrations.FirstOrDefault(r => r.AccountId == _accountId);

        lock (_gate)
        {
            if (!_active || registration is null)
            {
                return;
            }

            if (registration.State == RegistrationState.Registered)
            {
                _askedAgain = false;
                return;
            }

            if (registration is not { State: RegistrationState.Failed, Failure.Reason: var reason }
                || reason is not (PhoneFailureReason.Unauthorized or PhoneFailureReason.Forbidden or PhoneFailureReason.NotFound)
                || _askedAgain)
            {
                return;
            }

            _askedAgain = true;
        }

        _ = Task.Run(AskAgainAsync);
    }

    private async Task AskAgainAsync()
    {
        PhoneLogin? login;

        try
        {
            login = await _source.GetLoginAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return; // Without a new login, trying again would only be refused again.
        }

        lock (_gate)
        {
            // The same login would be refused again. A new sign-in id or name does not make it a different login.
            if (!_active || login is null || SameCredentials(login, _login))
            {
                return;
            }

            _login = login;
        }

        await RegisterAsync(login, CancellationToken.None).ConfigureAwait(false);
    }

    private static bool SameCredentials(PhoneLogin login, PhoneLogin? other) =>
        other is not null
        && login.Server == other.Server
        && string.Equals(login.UserName, other.UserName, StringComparison.Ordinal)
        && string.Equals(login.Domain, other.Domain, StringComparison.Ordinal)
        && string.Equals(login.Password, other.Password, StringComparison.Ordinal)
        && string.Equals(login.AuthorizationName, other.AuthorizationName, StringComparison.Ordinal);

    private void Detach()
    {
        lock (_gate)
        {
            if (_active)
            {
                _phone.SnapshotChanged -= OnSnapshot;
                _active = false;
            }
        }
    }
}
