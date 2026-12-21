// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Collections.Concurrent;

namespace Pondhawk.Phone.Provisioning.Tests;

/// <summary>The app's table of agents' extensions.</summary>
internal sealed class FakeStore : IAgentPhoneStore
{
    public ConcurrentDictionary<string, AgentPhone> Phones { get; } = new(StringComparer.Ordinal);

    /// <summary>Every write throws, as when the database is down.</summary>
    public bool FailWrites { get; set; }

    /// <summary>Runs just before a write, for races.</summary>
    public Action<string>? BeforeWrite { get; set; }

    public Task<AgentPhone?> FindAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(Phones.GetValueOrDefault(userId));

    public Task<bool> AddAsync(AgentPhone phone, CancellationToken cancellationToken)
    {
        Write("add");
        return Task.FromResult(Phones.TryAdd(phone.UserId, phone));
    }

    public Task<bool> SetNewestSignInAsync(string userId, string signInId, CancellationToken cancellationToken)
    {
        Write("sign-in");
        return Task.FromResult(Update(userId, p => true, p => p with { NewestSignIn = signInId }));
    }

    public Task<bool> ReplacePasswordAsync(string userId, string expected, string protectedPassword, CancellationToken cancellationToken)
    {
        Write("password");
        return Task.FromResult(Update(userId, p => p.ProtectedPassword == expected, p => p with { ProtectedPassword = protectedPassword }));
    }

    public Task DeleteAsync(string userId, CancellationToken cancellationToken)
    {
        Write("delete");
        Phones.TryRemove(userId, out _);
        return Task.CompletedTask;
    }

    private void Write(string what)
    {
        BeforeWrite?.Invoke(what);

        if (FailWrites)
        {
            throw new InvalidOperationException("The database is down.");
        }
    }

    private bool Update(string userId, Func<AgentPhone, bool> when, Func<AgentPhone, AgentPhone> change) =>
        Phones.TryGetValue(userId, out var phone) && when(phone) && Phones.TryUpdate(userId, change(phone), phone);
}

/// <summary>The PBX's provisioning service, with the range 900 to 902.</summary>
internal sealed class FakePbx : IPbxExtensions
{
    public ConcurrentDictionary<string, NewExtension> Extensions { get; } = new(StringComparer.Ordinal);

    public int Creates { get; private set; }

    /// <summary>Deletes and password changes throw <see cref="PbxRefusal.Unavailable"/>.</summary>
    public bool Down { get; set; }

    /// <summary>Answers 404 to everything, as a wrong address does.</summary>
    public bool WrongAddress { get; set; }

    public async Task<string> CreateAsync(NewExtension extension, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Creates++;

        var number = Enumerable.Range(900, 3).Select(n => $"{n}").FirstOrDefault(n => !Extensions.ContainsKey(n))
            ?? throw new PbxProvisioningException(PbxRefusal.RangeFull, "The range 900-902 is full.");
        Extensions[number] = extension;
        return number;
    }

    public Task DeleteAsync(string extension, CancellationToken cancellationToken)
    {
        Check();
        return Extensions.TryRemove(extension, out _)
            ? Task.CompletedTask
            : throw new PbxProvisioningException(PbxRefusal.NotFound, $"No extension {extension}.");
    }

    public Task ChangePasswordAsync(string extension, string password, CancellationToken cancellationToken)
    {
        Check();

        if (!Extensions.TryGetValue(extension, out var old))
        {
            throw new PbxProvisioningException(PbxRefusal.NotFound, $"No extension {extension}.");
        }

        Extensions[extension] = old with { Password = password };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult<IReadOnlyList<string>>([.. Extensions.Keys.Order(StringComparer.Ordinal)]);
    }

    private void Check()
    {
        if (WrongAddress)
        {
            throw new PbxProvisioningException(PbxRefusal.NotFound, "Not found.");
        }

        if (Down)
        {
            throw new PbxProvisioningException(PbxRefusal.Unavailable, "The PBX cannot be reached.");
        }
    }
}

internal static class Fakes
{
    public static readonly string Key = Convert.ToBase64String(new byte[32]);

    public static PhoneProvisioningOptions Options(string current = "k1", params string[] others)
    {
        var options = new PhoneProvisioningOptions
        {
            Server = new Uri("wss://pbx.example.test:8089/ws"),
            Domain = "pbx.example.test",
            CurrentMasterKey = current,
        };
        foreach (var id in others.Append(current))
        {
            options.MasterKeys[id] = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(id.PadRight(32, '.')));
        }

        return options;
    }
}
