// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using Microsoft.Extensions.Options;

namespace Pondhawk.Phone.Provisioning.Tests;

/// <summary>Agents get an extension, keep it, and lose it; their newest sign-in takes the calls.</summary>
public sealed class AgentPhonesTests : IDisposable
{
    private readonly FakeStore _store = new();
    private readonly FakePbx _pbx = new();
    private readonly AgentPhones _phones;

    public AgentPhonesTests() => _phones = new AgentPhones(
        _store,
        _pbx,
        Options.Create(Fakes.Options()));

    public void Dispose() => _phones.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_agent_gets_the_next_free_extension_with_a_strong_password_kept_encrypted()
    {
        var phone = await _phones.ProvideAsync("ann", "Ann Lee", Token);

        phone.Extension.ShouldBe("900");
        var created = _pbx.Extensions["900"];
        created.DisplayName.ShouldBe("Ann Lee");
        created.Password.Length.ShouldBe(32);
        created.Password.ShouldMatch("^[A-Za-z0-9]+$");
        _store.Phones["ann"].ProtectedPassword.ShouldNotContain(created.Password);
    }

    [Fact]
    public async Task An_agent_keeps_one_extension_even_when_asked_twice_at_once()
    {
        await Task.WhenAll(_phones.ProvideAsync("ann", "Ann", Token), _phones.ProvideAsync("ann", "Ann", Token));

        _pbx.Creates.ShouldBe(1);
        _pbx.Extensions.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_extension_whose_password_could_not_be_saved_is_deleted_again()
    {
        _store.FailSaving = true;

        await Should.ThrowAsync<InvalidOperationException>(() => _phones.ProvideAsync("ann", "Ann", Token));

        _pbx.Extensions.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_full_range_says_so()
    {
        foreach (var user in new[] { "a", "b", "c" })
        {
            await _phones.ProvideAsync(user, user, Token);
        }

        var refused = await Should.ThrowAsync<PbxProvisioningException>(() => _phones.ProvideAsync("d", "d", Token));
        refused.Reason.ShouldBe(PbxRefusal.RangeFull);
        _store.Phones.ContainsKey("d").ShouldBeFalse();
    }

    [Fact]
    public async Task Removing_an_agent_deletes_the_extension_and_the_password_even_if_the_PBX_lost_it_already()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        await _phones.ProvideAsync("bob", "Bob", Token);
        _pbx.Extensions.TryRemove("901", out _);

        await _phones.RemoveAsync("ann", Token);
        await _phones.RemoveAsync("bob", Token);
        await _phones.RemoveAsync("nobody", Token);

        _pbx.Extensions.ShouldBeEmpty();
        _store.Phones.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_sign_in_gets_the_login_and_makes_the_earlier_one_step_aside()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);

        var first = (await _phones.SignInAsync("ann", "Ann Lee", Token))!;
        first.Server.ShouldBe(new Uri("wss://pbx.example.test:8089/ws"));
        first.UserName.ShouldBe("900");
        first.Domain.ShouldBe("pbx.example.test");
        first.Password.ShouldBe(_pbx.Extensions["900"].Password);
        first.DisplayName.ShouldBe("Ann Lee");
        (await _phones.IsNewestAsync("ann", first.SignInId, Token)).ShouldBe(true);

        var second = (await _phones.SignInAsync("ann", null, Token))!;
        second.SignInId.ShouldNotBe(first.SignInId);
        (await _phones.IsNewestAsync("ann", first.SignInId, Token)).ShouldBe(false);
        (await _phones.IsNewestAsync("ann", second.SignInId, Token)).ShouldBe(true);
    }

    [Fact]
    public async Task A_user_without_an_extension_gets_no_login_and_no_sign_in_is_theirs()
    {
        (await _phones.SignInAsync("ann", null, Token)).ShouldBeNull();
        (await _phones.IsNewestAsync("ann", "anything", Token)).ShouldBeNull();
    }

    [Fact]
    public async Task A_sign_in_moves_a_password_to_the_current_master_key()
    {
        using (var before = new AgentPhones(_store, _pbx, Options.Create(Fakes.Options("k1"))))
        {
            await before.ProvideAsync("ann", "Ann Lee", Token);
        }

        _store.Phones["ann"].ProtectedPassword.ShouldStartWith("v1.k1.");

        using var after = new AgentPhones(_store, _pbx, Options.Create(Fakes.Options("k2", "k1")));
        var login = (await after.SignInAsync("ann", null, Token))!;

        login.Password.ShouldBe(_pbx.Extensions["900"].Password);
        _store.Phones["ann"].ProtectedPassword.ShouldStartWith("v1.k2.");
    }
}
