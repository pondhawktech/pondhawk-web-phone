// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Collections.Concurrent;

namespace Pondhawk.Phone.Provisioning.Tests;

/// <summary>The app's table of agents' extensions.</summary>
internal sealed class FakeStore : IAgentPhoneStore
{
    public ConcurrentDictionary<string, AgentPhone> Phones { get; } = new(StringComparer.Ordinal);

    public bool FailSaving { get; set; }

    public Task<AgentPhone?> FindAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(Phones.GetValueOrDefault(userId));

    public Task SaveAsync(AgentPhone phone, CancellationToken cancellationToken)
    {
        if (FailSaving)
        {
            throw new InvalidOperationException("The database is down.");
        }

        Phones[phone.UserId] = phone;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string userId, CancellationToken cancellationToken)
    {
        Phones.TryRemove(userId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>The PBX's provisioning service, with the range 900 to 902.</summary>
internal sealed class FakePbx : IPbxExtensions
{
    public ConcurrentDictionary<string, NewExtension> Extensions { get; } = new(StringComparer.Ordinal);

    public int Creates { get; private set; }

    public async Task<string> CreateAsync(NewExtension extension, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Creates++;

        var number = Enumerable.Range(900, 3).Select(n => $"{n}").FirstOrDefault(n => !Extensions.ContainsKey(n))
            ?? throw new PbxProvisioningException(PbxRefusal.RangeFull, "The range 900-902 is full.");
        Extensions[number] = extension;
        return number;
    }

    public Task DeleteAsync(string extension, CancellationToken cancellationToken) =>
        Extensions.TryRemove(extension, out _)
            ? Task.CompletedTask
            : throw new PbxProvisioningException(PbxRefusal.NotFound, $"No extension {extension}.");

    public Task ChangePasswordAsync(string extension, string password, CancellationToken cancellationToken)
    {
        if (!Extensions.TryGetValue(extension, out var old))
        {
            throw new PbxProvisioningException(PbxRefusal.NotFound, $"No extension {extension}.");
        }

        Extensions[extension] = old with { Password = password };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([.. Extensions.Keys.Order(StringComparer.Ordinal)]);
}
