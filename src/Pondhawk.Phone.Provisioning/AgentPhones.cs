// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
/// <remarks>
/// Safe with several servers of the app on one store: the store's conditional writes decide every race, and the lock
/// here only saves a server from racing itself. Once a change has reached the PBX it is finished, or undone, even when
/// the caller gives up waiting.
/// </remarks>
public sealed partial class AgentPhones : IDisposable
{
    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly IAgentPhoneStore _store;
    private readonly IPbxExtensions _pbx;
    private readonly PasswordProtector _protector;
    private readonly PhoneProvisioningOptions _options;
    private readonly ILogger _logger;

    /// <summary>Creates the service.</summary>
    public AgentPhones(
        IAgentPhoneStore store,
        IPbxExtensions pbx,
        IOptions<PhoneProvisioningOptions> options,
        ILogger<AgentPhones>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _pbx = pbx ?? throw new ArgumentNullException(nameof(pbx));
        _options = options.Value;
        _protector = new PasswordProtector(_options.MasterKeys, _options.CurrentMasterKey);
        _logger = logger ?? NullLogger<AgentPhones>.Instance;
    }

    /// <summary>Gives the user an extension, unless they have one.</summary>
    /// <param name="userId">The app's id of the user.</param>
    /// <param name="displayName">The name other phones show. Letters the PBX does not take are replaced.</param>
    /// <param name="cancellationToken">Stops the wait, but not a change the PBX has begun.</param>
    /// <returns>The user's extension.</returns>
    /// <exception cref="PbxProvisioningException">The PBX refused, for example because the range is full.</exception>
    public async Task<AgentPhone> ProvideAsync(string userId, string displayName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(displayName);
        await _changing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (await _store.FindAsync(userId, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                return existing;
            }

            var password = NewPassword();
            var extension = await _pbx.CreateAsync(new NewExtension(PbxName(displayName), password), CancellationToken.None)
                .ConfigureAwait(false);
            var phone = new AgentPhone(userId, extension, _protector.Protect(password));
            bool added;

            try
            {
                added = await _store.AddAsync(phone, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // An extension nobody knows the password of would only take up a number.
                await DeleteUnusedAsync(extension).ConfigureAwait(false);
                throw;
            }

            if (!added)
            {
                // Another server of the app gave the user an extension at the same time. Theirs counts.
                await DeleteUnusedAsync(extension).ConfigureAwait(false);
                return await _store.FindAsync(userId, CancellationToken.None).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The store refused to add an extension for '{userId}', and has none.");
            }

            Log.Created(_logger, extension, userId);
            return phone;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Takes the user's extension away. Its phone, if open, is refused at its next registration.</summary>
    /// <exception cref="PbxProvisioningException">The PBX could not delete it. The user keeps it; try again.</exception>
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

            // Forgotten first: the PBX gives a deleted number to the next agent, and a record that outlived its
            // extension would then act on theirs.
            await _store.DeleteAsync(userId, CancellationToken.None).ConfigureAwait(false);

            try
            {
                await DeleteExtensionAsync(phone.Extension).ConfigureAwait(false);
            }
            catch
            {
                // The extension is still there, so it is safe to remember it again, and to try again later.
                if (!await _store.AddAsync(phone, CancellationToken.None).ConfigureAwait(false))
                {
                    Log.Orphaned(_logger, phone.Extension, userId);
                }

                throw;
            }

            Log.Deleted(_logger, phone.Extension, userId);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Gives the user's extension a new password. Their open phone is refused at its next registration, asks the app
    /// for its login once more, and goes on with the new password.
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
            await _pbx.ChangePasswordAsync(phone.Extension, password, CancellationToken.None).ConfigureAwait(false);
            bool replaced;

            try
            {
                replaced = await _store.ReplacePasswordAsync(
                    userId, phone.ProtectedPassword, _protector.Protect(password), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Put the PBX back, so that what the store holds still works.
                await RestorePasswordAsync(phone).ConfigureAwait(false);
                throw;
            }

            if (!replaced)
            {
                // Changed or removed by another server meanwhile: the PBX follows the store.
                if (await _store.FindAsync(userId, CancellationToken.None).ConfigureAwait(false) is not { } now)
                {
                    return false;
                }

                await RestorePasswordAsync(now).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Gives the login for a phone of the user, with a new sign-in id. It becomes their newest sign-in only when the
    /// phone has registered and claims it (<see cref="ClaimAsync"/>), so that a tab or computer that never registers
    /// takes nothing from the phone in use.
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

        var password = _protector.Unprotect(phone.ProtectedPassword);
        var signIn = Guid.NewGuid().ToString("N");

        // A password under an older master key moves to the current one, so that the old key can be retired. Only
        // if nobody changed it meanwhile.
        if (!_protector.IsUnderCurrentKey(phone.ProtectedPassword))
        {
            await _store.ReplacePasswordAsync(userId, phone.ProtectedPassword, _protector.Protect(password), cancellationToken)
                .ConfigureAwait(false);
        }

        return new PhoneLoginResponse(server, phone.Extension, _options.Domain, password, displayName, signIn);
    }

    /// <summary>
    /// Makes <paramref name="signInId"/> the user's newest sign-in, after its phone registered. Their other phones stop
    /// at their next check.
    /// </summary>
    /// <returns>False when the user has no extension.</returns>
    public Task<bool> ClaimAsync(string userId, string signInId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(signInId);
        return _store.SetNewestSignInAsync(userId, signInId, cancellationToken);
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

    /// <summary>
    /// The name as the PBX takes it: 1 to 40 letters, digits, spaces and <c>. , ' _ -</c>. Accents are dropped
    /// ("José Núñez" is "Jose Nunez"), anything else becomes a space.
    /// </summary>
    internal static string PbxName(string displayName)
    {
        var name = new StringBuilder(displayName.Length);

        foreach (var c in displayName)
        {
            var allowed = char.IsAsciiLetterOrDigit(c) || c is '.' or ',' or '\'' or '_' or '-';
            name.Append(allowed ? c.ToString() : Latin.GetValueOrDefault(c, " "));
        }

        var clean = string.Join(' ', name.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        clean = clean.Length > 40 ? clean[..40].TrimEnd() : clean;
        return clean.Length == 0 ? "Agent" : clean;
    }

    // Latin letters with accents, as plain letters. A table, not Unicode normalization, because apps may run with
    // invariant globalization, where normalization does nothing.
    private static readonly Dictionary<char, string> Latin = new[]
    {
        ("A", "ÀÁÂÃÄÅĀĂĄ"), ("a", "àáâãäåāăą"), ("AE", "Æ"), ("ae", "æ"), ("C", "ÇĆĈĊČ"), ("c", "çćĉċč"),
        ("D", "ĎĐÐ"), ("d", "ďđð"), ("E", "ÈÉÊËĒĔĖĘĚ"), ("e", "èéêëēĕėęě"), ("G", "ĜĞĠĢ"), ("g", "ĝğġģ"),
        ("H", "ĤĦ"), ("h", "ĥħ"), ("I", "ÌÍÎÏĨĪĬĮİ"), ("i", "ìíîïĩīĭįı"), ("J", "Ĵ"), ("j", "ĵ"), ("K", "Ķ"),
        ("k", "ķ"), ("L", "ĹĻĽĿŁ"), ("l", "ĺļľŀł"), ("N", "ÑŃŅŇ"), ("n", "ñńņň"), ("O", "ÒÓÔÕÖØŌŎŐ"),
        ("o", "òóôõöøōŏő"), ("OE", "Œ"), ("oe", "œ"), ("R", "ŔŖŘ"), ("r", "ŕŗř"), ("S", "ŚŜŞŠ"), ("s", "śŝşš"),
        ("ss", "ß"), ("T", "ŢŤŦ"), ("t", "ţťŧ"), ("Th", "Þ"), ("th", "þ"), ("U", "ÙÚÛÜŨŪŬŮŰŲ"),
        ("u", "ùúûüũūŭůűų"), ("W", "Ŵ"), ("w", "ŵ"), ("Y", "ÝŸŶ"), ("y", "ýÿŷ"), ("Z", "ŹŻŽ"), ("z", "źżž"),
    }.SelectMany(p => p.Item2.Select(c => (c, p.Item1))).ToDictionary(p => p.c, p => p.Item2);

    // 404 counts as "already gone" only when the PBX can be asked and does not list it, so that a wrong address,
    // which also answers 404, never passes for a deleted extension.
    private async Task DeleteExtensionAsync(string extension)
    {
        try
        {
            await _pbx.DeleteAsync(extension, CancellationToken.None).ConfigureAwait(false);
        }
        catch (PbxProvisioningException exception) when (exception.Reason == PbxRefusal.NotFound)
        {
            if ((await _pbx.ListAsync(CancellationToken.None).ConfigureAwait(false)).Contains(extension))
            {
                throw new PbxProvisioningException(
                    PbxRefusal.Invalid, $"The PBX answered 404 for extension {extension}, which it lists. Check the service's address.", exception);
            }
        }
    }

    private async Task DeleteUnusedAsync(string extension)
    {
        try
        {
            await DeleteExtensionAsync(extension).ConfigureAwait(false);
        }
        catch (PbxProvisioningException exception)
        {
            Log.OrphanedNew(_logger, exception, extension);
        }
    }

    private async Task RestorePasswordAsync(AgentPhone phone)
    {
        try
        {
            await _pbx.ChangePasswordAsync(phone.Extension, _protector.Unprotect(phone.ProtectedPassword), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (PbxProvisioningException exception)
        {
            Log.PasswordsDiffer(_logger, exception, phone.Extension, phone.UserId);
        }
    }

    // 32 letters and digits, as the PBX's provisioning service requires.
    private static string NewPassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32);

    private static partial class Log
    {
        [LoggerMessage(EventId = 7001, Level = LogLevel.Information, Message = "Extension {Extension} created for user {UserId}")]
        public static partial void Created(ILogger logger, string extension, string userId);

        [LoggerMessage(EventId = 7002, Level = LogLevel.Information, Message = "Extension {Extension} of user {UserId} deleted")]
        public static partial void Deleted(ILogger logger, string extension, string userId);

        [LoggerMessage(EventId = 7003, Level = LogLevel.Error,
            Message = "Extension {Extension} was made for nobody and could not be deleted. Delete it on the PBX.")]
        public static partial void OrphanedNew(ILogger logger, Exception exception, string extension);

        [LoggerMessage(EventId = 7004, Level = LogLevel.Error,
            Message = "Extension {Extension} of user {UserId} could not be deleted, nor remembered again. Delete it on the PBX.")]
        public static partial void Orphaned(ILogger logger, string extension, string userId);

        [LoggerMessage(EventId = 7005, Level = LogLevel.Error,
            Message = "The PBX and the app hold different passwords for extension {Extension} of user {UserId}. Change its password again.")]
        public static partial void PasswordsDiffer(ILogger logger, Exception exception, string extension, string userId);
    }
}
