// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Security.Cryptography;
using System.Text;

namespace Pondhawk.Phone.Provisioning;

/// <summary>
/// Encrypts extension passwords under a master key that is never in the database, as pondhawk-identity's
/// <c>SecretProtector</c> does. The keys are settings, <c>Phone:MasterKeys:&lt;id&gt;</c> and
/// <c>Phone:CurrentMasterKey</c>: under Pondhawk One, mission secrets. A backup of the database is useless without them.
/// </summary>
/// <remarks>
/// Each value names the key it is under, so a new key can be made current while values under the old one stay readable
/// until they are rewritten.
/// </remarks>
internal sealed class PasswordProtector
{
    private const string Version = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly Dictionary<string, byte[]> _keys;
    private readonly string _current;

    /// <exception cref="InvalidOperationException">The keys are unusable. Nothing of their material is included.</exception>
    public PasswordProtector(IReadOnlyDictionary<string, string> masterKeys, string? currentMasterKey)
    {
        ArgumentNullException.ThrowIfNull(masterKeys);

        if (masterKeys.Count == 0 || string.IsNullOrWhiteSpace(currentMasterKey))
        {
            throw new InvalidOperationException(
                "Phone:MasterKeys and Phone:CurrentMasterKey are not set. The phone's passwords need a master key: a mission " +
                "secret under Pondhawk One, 32 random bytes in base64.");
        }

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var (id, encoded) in masterKeys)
        {
            var key = new byte[32];

            if (id.Contains('.', StringComparison.Ordinal)
                || !Convert.TryFromBase64String(encoded ?? "", key, out var written)
                || written != key.Length)
            {
                throw new InvalidOperationException(
                    $"Phone:MasterKeys: master key '{id}' must be 32 bytes, base64 encoded, and its id may not contain a dot.");
            }

            _keys[id] = key;
        }

        if (!_keys.ContainsKey(currentMasterKey))
        {
            throw new InvalidOperationException($"Phone:CurrentMasterKey names '{currentMasterKey}', which is not among Phone:MasterKeys.");
        }

        _current = currentMasterKey;
    }

    /// <summary>Encrypts under the current master key.</summary>
    public string Protect(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        var data = Encoding.UTF8.GetBytes(password);
        var packed = new byte[NonceSize + TagSize + data.Length];
        RandomNumberGenerator.Fill(packed.AsSpan(0, NonceSize));

        using var aes = new AesGcm(_keys[_current], TagSize);
        aes.Encrypt(
            packed.AsSpan(0, NonceSize), data, packed.AsSpan(NonceSize + TagSize), packed.AsSpan(NonceSize, TagSize),
            Encoding.UTF8.GetBytes(_current));

        return $"{Version}.{_current}.{Convert.ToBase64String(packed)}";
    }

    /// <summary>Decrypts.</summary>
    /// <exception cref="CryptographicException">The value was altered, or its master key is not among the settings.</exception>
    public string Unprotect(string protectedPassword)
    {
        ArgumentNullException.ThrowIfNull(protectedPassword);

        var parts = protectedPassword.Split('.', 3);

        if (parts.Length != 3 || parts[0] != Version)
        {
            throw new CryptographicException("The value is not in the protected format.");
        }

        if (!_keys.TryGetValue(parts[1], out var key))
        {
            throw new CryptographicException($"Master key '{parts[1]}' is not among Phone:MasterKeys.");
        }

        byte[] packed;

        try
        {
            packed = Convert.FromBase64String(parts[2]);
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("The value is not in the protected format.", exception);
        }

        if (packed.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("The value is not in the protected format.");
        }

        var data = new byte[packed.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            packed.AsSpan(0, NonceSize), packed.AsSpan(NonceSize + TagSize), packed.AsSpan(NonceSize, TagSize), data,
            Encoding.UTF8.GetBytes(parts[1]));

        return Encoding.UTF8.GetString(data);
    }

    /// <summary>Whether the value is under the current master key.</summary>
    public bool IsUnderCurrentKey(string protectedPassword) =>
        protectedPassword.StartsWith($"{Version}.{_current}.", StringComparison.Ordinal);
}
