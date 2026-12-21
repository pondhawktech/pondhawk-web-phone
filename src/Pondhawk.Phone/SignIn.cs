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
    string? SignInId = null)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"PhoneLogin {{ Server = {Server}, UserName = {UserName}, Domain = {Domain}, Password = ***, SignInId = {SignInId} }}";
}

/// <summary>
/// Where the phone gets its login: usually the app's server, which keeps one extension per agent.
/// </summary>
public interface IPhoneLoginSource
{
    /// <summary>The signed-in user's login, or <see langword="null"/> when they have no phone.</summary>
    /// <remarks>Throw when it cannot be had now: the phone tries again later.</remarks>
    Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Makes <paramref name="login"/> the user's newest sign-in, the one that takes the calls. The phone calls it once
    /// it has registered with the login, so that a tab or computer that never registers takes nothing away.
    /// </summary>
    Task ClaimAsync(PhoneLogin login, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Whether <paramref name="login"/> belongs to the user's newest sign-in. Asked before each registration after the
    /// first. Throw when the answer is not known: the phone then goes on registering.
    /// </summary>
    Task<bool> IsCurrentAsync(PhoneLogin login, CancellationToken cancellationToken);
}

/// <summary>How far a <see cref="PhoneSignIn"/> got.</summary>
public enum PhoneSignInState
{
    /// <summary>Not started, or stopped.</summary>
    Stopped = 0,

    /// <summary>Getting the login from the app.</summary>
    Starting = 1,

    /// <summary>The app could not be reached for the login. It is asked again, less and less often.</summary>
    AppUnreachable = 2,

    /// <summary>The user has no phone: the app gave no login.</summary>
    NoPhone = 3,

    /// <summary>The phone has its login. The registration tells the rest.</summary>
    SignedIn = 4,
}

/// <summary>
/// Registers the phone with the login an <see cref="IPhoneLoginSource"/> gives, and keeps it registered: when the PBX
/// refuses the login, it asks for the login once more, in case it changed. Refused again, it stops, because the PBX
/// blocks an address that keeps trying a refused login. Asking the app is safe to repeat, and is repeated while the
/// app cannot be reached.
/// </summary>
public sealed class PhoneSignIn : IDisposable
{
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private readonly IPhoneClient _phone;
    private readonly IPhoneLoginSource _source;
    private readonly AccountId _accountId;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private CancellationTokenSource _run = new();
    private PhoneLogin? _login;
    private bool _askedAgain;
    private bool _claimed;
    private bool _active;

    /// <summary>Creates the sign-in. Nothing happens until <see cref="StartAsync"/>.</summary>
    public PhoneSignIn(IPhoneClient phone, IPhoneLoginSource source, AccountId? accountId = null, TimeProvider? time = null)
    {
        _phone = phone ?? throw new ArgumentNullException(nameof(phone));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _accountId = accountId ?? AccountId.Primary;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised when <see cref="State"/> changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>How far the sign-in got.</summary>
    public PhoneSignInState State { get; private set; }

    /// <summary>
    /// Gets the login and registers: again on this computer, when another one took over. While the app cannot be
    /// reached, it keeps asking, until it gets an answer or <paramref name="cancellationToken"/> stops it.
    /// </summary>
    public async Task<CommandResult> StartAsync(CancellationToken cancellationToken = default)
    {
        CancellationToken run;

        lock (_gate)
        {
            _run.Cancel();
            _run.Dispose();
            _run = new CancellationTokenSource();
            run = _run.Token;
        }

        using var both = CancellationTokenSource.CreateLinkedTokenSource(run, cancellationToken);
        SetState(PhoneSignInState.Starting);
        var login = await AskAsync(both.Token).ConfigureAwait(false);

        if (login is null)
        {
            SetState(PhoneSignInState.NoPhone);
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
            _claimed = false;
        }

        SetState(PhoneSignInState.SignedIn);
        return await RegisterAsync(login, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Unregisters, and stops keeping the phone registered.</summary>
    public Task<CommandResult> StopAsync(CancellationToken cancellationToken = default)
    {
        Detach();
        return _phone.UnregisterAsync(_accountId, cancellationToken);
    }

    /// <summary>Stops keeping the phone registered, without unregistering.</summary>
    public void Dispose()
    {
        Detach();
        _run.Dispose();
    }

    // Asks the app until it answers: a null answer is an answer.
    private async Task<PhoneLogin?> AskAsync(CancellationToken cancellationToken)
    {
        for (var wait = FirstWait; ; wait = Min(wait * 2, LongestWait))
        {
            try
            {
                return await _source.GetLoginAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                SetState(PhoneSignInState.AppUnreachable);
            }

            await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<CommandResult> RegisterAsync(PhoneLogin login, CancellationToken cancellationToken) =>
        _phone.RegisterAsync(
            new RegistrationRequest(
                _accountId, login.UserName, login.Domain, login.Password, login.DisplayName, login.AuthorizationName)
            {
                Server = login.Server,
                IsCurrent = token => IsCurrentAsync(login, token),
            },
            cancellationToken);

    private async Task<bool> IsCurrentAsync(PhoneLogin login, CancellationToken cancellationToken)
    {
        // Not claimed yet, as when the app could not be reached after the first registration: claim it now. It is
        // this phone's, since nothing newer has registered.
        if (!Claimed(login))
        {
            await ClaimAsync(login, cancellationToken).ConfigureAwait(false);
            return true;
        }

        return await _source.IsCurrentAsync(login, cancellationToken).ConfigureAwait(false);
    }

    private bool Claimed(PhoneLogin login)
    {
        lock (_gate)
        {
            return !ReferenceEquals(login, _login) || _claimed;
        }
    }

    private async Task ClaimAsync(PhoneLogin login, CancellationToken cancellationToken)
    {
        await _source.ClaimAsync(login, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (ReferenceEquals(login, _login))
            {
                _claimed = true;
            }
        }
    }

    private void OnSnapshot(object? sender, PhoneSnapshot snapshot)
    {
        var registration = snapshot.Registrations.FirstOrDefault(r => r.AccountId == _accountId);
        PhoneLogin? claim = null;

        lock (_gate)
        {
            if (!_active || registration is null)
            {
                return;
            }

            if (registration.State == RegistrationState.Registered)
            {
                _askedAgain = false;

                if (_claimed)
                {
                    return;
                }

                claim = _login;
            }
            else if (registration is not { State: RegistrationState.Failed, Failure.Reason: var reason }
                || reason is not (PhoneFailureReason.Unauthorized or PhoneFailureReason.Forbidden or PhoneFailureReason.NotFound)
                || _askedAgain)
            {
                return;
            }
            else
            {
                _askedAgain = true;
            }
        }

        if (claim is not null)
        {
            // Best effort: the next check claims it, if this cannot.
            _ = Task.Run(async () =>
            {
                try
                {
                    await ClaimAsync(claim, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Claimed at the next check.
                }
            });
            return;
        }

        _ = Task.Run(AskAgainAsync);
    }

    private async Task AskAgainAsync()
    {
        PhoneLogin? login;
        CancellationToken run;

        lock (_gate)
        {
            run = _run.Token;
        }

        try
        {
            login = await AskAsync(run).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_gate)
        {
            // The same login would be refused again. A new sign-in id or name does not make it a different login.
            if (!_active || (login is not null && SameCredentials(login, _login)))
            {
                return;
            }

            if (login is not null)
            {
                _login = login;
                _claimed = false;
            }
        }

        if (login is null)
        {
            SetState(PhoneSignInState.NoPhone);
            return;
        }

        SetState(PhoneSignInState.SignedIn);
        await RegisterAsync(login, CancellationToken.None).ConfigureAwait(false);
    }

    private void SetState(PhoneSignInState state)
    {
        lock (_gate)
        {
            if (State == state)
            {
                return;
            }

            State = state;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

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
            _run.Cancel();

            if (_active)
            {
                _phone.SnapshotChanged -= OnSnapshot;
                _active = false;
            }

            State = PhoneSignInState.Stopped;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
