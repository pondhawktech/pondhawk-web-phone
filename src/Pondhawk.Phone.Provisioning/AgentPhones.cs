// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Pondhawk.Phone.Provisioning;

/// <summary>Where the phones of this app connect.</summary>
public sealed class PhoneProvisioningOptions
{
    /// <summary>The PBX's secure WebSocket, such as <c>wss://pbx.example.com:8089/ws</c>.</summary>
    public Uri? Server { get; set; }

    /// <summary>The SIP domain of the PBX.</summary>
    public string Domain { get; set; } = "";

    /// <summary>
    /// The master keys that encrypt the extensions' passwords, by id: 32 random bytes each, base64 encoded. Under Pondhawk
    /// One, mission secrets (<c>Phone:MasterKeys:&lt;id&gt;</c>). Keep a key while any password is under it.
    /// </summary>
    public Dictionary<string, string> MasterKeys { get; } = new(StringComparer.Ordinal);

    /// <summary>The id of the master key new passwords are encrypted under; one of <see cref="MasterKeys"/>.</summary>
    public string? CurrentMasterKey { get; set; }
}

/// <summary>
/// Gives agents their extensions and takes them away, and signs their phones in. The app calls
/// <see cref="ProvideAsync"/> when a user becomes an agent and <see cref="RemoveAsync"/> when they stop being one.
/// </summary>
public sealed class AgentPhones : IDisposable
{
    // One server's calls for the same user must not create two extensions.
    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly IAgentPhoneStore _store;
    private readonly IPbxExtensions _pbx;
    private readonly PasswordProtector _protector;
    private readonly PhoneProvisioningOptions _options;

    /// <summary>Creates the service.</summary>
    public AgentPhones(
        IAgentPhoneStore store,
        IPbxExtensions pbx,
        IOptions<PhoneProvisioningOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _pbx = pbx ?? throw new ArgumentNullException(nameof(pbx));
        _options = options.Value;
        _protector = new PasswordProtector(_options.MasterKeys, _options.CurrentMasterKey);
    }

    /// <summary>Gives the user an extension, unless they have one.</summary>
    /// <returns>The user's extension.</returns>
    /// <exception cref="PbxProvisioningException">The PBX refused, for example because the range is full.</exception>
    public async Task<AgentPhone> ProvideAsync(string userId, string displayName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                return existing;
            }

            var password = NewPassword();
            var extension = await _pbx.CreateAsync(new NewExtension(displayName, password), cancellationToken).ConfigureAwait(false);
            var phone = new AgentPhone(userId, extension, _protector.Protect(password));

            try
            {
                await _store.SaveAsync(phone, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // An extension nobody knows the password of would only take up a number.
                await _pbx.DeleteAsync(extension, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            return phone;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Takes the user's extension away. Its phone, if open, is refused at its next registration.</summary>
    public async Task RemoveAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is not { } phone)
            {
                return;
            }

            try
            {
                await _pbx.DeleteAsync(phone.Extension, cancellationToken).ConfigureAwait(false);
            }
            catch (PbxProvisioningException exception) when (exception.Reason == PbxRefusal.NotFound)
            {
                // Already gone.
            }

            await _store.DeleteAsync(userId, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Gives the user's extension a new password. Their open phone is refused at its next registration, asks for the
    /// login again, and goes on with the new one.
    /// </summary>
    /// <returns>False when the user has no extension.</returns>
    public async Task<bool> ChangePasswordAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is not { } phone)
            {
                return false;
            }

            var password = NewPassword();
            await _pbx.ChangePasswordAsync(phone.Extension, password, cancellationToken).ConfigureAwait(false);
            await _store.SaveAsync(phone with { ProtectedPassword = _protector.Protect(password) }, CancellationToken.None)
                .ConfigureAwait(false);
            return true;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Signs in a phone of the user, which becomes their newest, and gives its login. Their other phones stop at their
    /// next registration.
    /// </summary>
    /// <returns>The login, or <see langword="null"/> when the user has no extension.</returns>
    public async Task<PhoneLoginResponse?> SignInAsync(
        string userId,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var server = _options.Server ?? throw new InvalidOperationException("PhoneProvisioningOptions.Server is not set.");

        if (await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is not { } phone)
        {
            return null;
        }

        var signIn = Guid.NewGuid().ToString("N");
        var password = _protector.Unprotect(phone.ProtectedPassword);

        // A password under an older master key moves to the current one, so that the old key can be retired.
        var stored = _protector.IsUnderCurrentKey(phone.ProtectedPassword) ? phone.ProtectedPassword : _protector.Protect(password);
        await _store.SaveAsync(phone with { NewestSignIn = signIn, ProtectedPassword = stored }, cancellationToken).ConfigureAwait(false);

        return new PhoneLoginResponse(server, phone.Extension, _options.Domain, password, displayName, signIn);
    }

    /// <summary>Whether <paramref name="signInId"/> is still the user's newest sign-in.</summary>
    /// <returns><see langword="null"/> when the user has no extension.</returns>
    public async Task<bool?> IsNewestAsync(string userId, string signInId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is { } phone
            ? string.Equals(phone.NewestSignIn, signInId, StringComparison.Ordinal)
            : null;
    }

    /// <inheritdoc />
    public void Dispose() => _changing.Dispose();

    // 32 letters and digits, as the PBX's provisioning service requires.
    private static string NewPassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);
}
