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
        _store.FailWrites = true;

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
    public async Task A_sign_in_gets_the_login_and_once_claimed_makes_the_earlier_one_step_aside()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);

        var first = (await _phones.SignInAsync("ann", "Ann Lee", Token))!;
        first.Server.ShouldBe(new Uri("wss://pbx.example.test:8089/ws"));
        first.UserName.ShouldBe("900");
        first.Domain.ShouldBe("pbx.example.test");
        first.Password.ShouldBe(_pbx.Extensions["900"].Password);
        first.DisplayName.ShouldBe("Ann Lee");
        (await _phones.ClaimAsync("ann", first.SignInId, Token)).ShouldBeTrue();
        (await _phones.IsNewestAsync("ann", first.SignInId, Token)).ShouldBe(true);

        var second = (await _phones.SignInAsync("ann", null, Token))!;
        second.SignInId.ShouldNotBe(first.SignInId);
        (await _phones.IsNewestAsync("ann", first.SignInId, Token)).ShouldBe(true, "a login nobody registered with takes nothing");

        await _phones.ClaimAsync("ann", second.SignInId, Token);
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

    [Fact]
    public async Task A_failed_removal_keeps_the_agent_so_that_it_can_be_tried_again()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        _pbx.Down = true;

        (await Should.ThrowAsync<PbxProvisioningException>(() => _phones.RemoveAsync("ann", Token))).Reason.ShouldBe(PbxRefusal.Unavailable);

        _store.Phones.ContainsKey("ann").ShouldBeTrue();
        _pbx.Down = false;
        await _phones.RemoveAsync("ann", Token);
        _pbx.Extensions.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_removal_whose_record_could_not_be_deleted_never_touches_the_extension()
    {
        // Otherwise the PBX would give the number to the next agent, and the old record would act on theirs.
        await _phones.ProvideAsync("ann", "Ann", Token);
        _store.FailWrites = true;

        await Should.ThrowAsync<InvalidOperationException>(() => _phones.RemoveAsync("ann", Token));

        _pbx.Extensions.ContainsKey("900").ShouldBeTrue();
        _store.Phones["ann"].Extension.ShouldBe("900");
    }

    [Fact]
    public async Task A_wrong_address_does_not_pass_for_a_deleted_extension()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        _pbx.WrongAddress = true;

        await Should.ThrowAsync<PbxProvisioningException>(() => _phones.RemoveAsync("ann", Token));

        _store.Phones.ContainsKey("ann").ShouldBeTrue();
    }

    [Fact]
    public async Task Two_servers_giving_one_agent_an_extension_at_once_leave_one_extension()
    {
        _store.BeforeWrite = what =>
        {
            if (what == "add" && !_store.Phones.ContainsKey("ann"))
            {
                _store.Phones["ann"] = new AgentPhone("ann", "902", "theirs");
            }
        };

        var phone = await _phones.ProvideAsync("ann", "Ann", Token);

        phone.Extension.ShouldBe("902");
        _pbx.Extensions.ContainsKey("900").ShouldBeFalse("ours is deleted again");
    }

    [Fact]
    public async Task A_password_change_reaches_the_PBX_and_the_store()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        var before = _pbx.Extensions["900"].Password;

        (await _phones.ChangePasswordAsync("ann", Token)).ShouldBeTrue();
        (await _phones.ChangePasswordAsync("nobody", Token)).ShouldBeFalse();

        var login = (await _phones.SignInAsync("ann", null, Token))!;
        login.Password.ShouldNotBe(before);
        login.Password.ShouldBe(_pbx.Extensions["900"].Password);
    }

    [Fact]
    public async Task A_password_change_the_store_could_not_save_is_undone_on_the_PBX()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        var before = _pbx.Extensions["900"].Password;
        _store.FailWrites = true;

        await Should.ThrowAsync<InvalidOperationException>(() => _phones.ChangePasswordAsync("ann", Token));

        _pbx.Extensions["900"].Password.ShouldBe(before);
    }

    [Fact]
    public async Task A_sign_in_during_a_password_change_does_not_put_the_old_password_back()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        _store.BeforeWrite = what =>
        {
            if (what == "sign-in")
            {
                _store.BeforeWrite = null;
                _phones.ChangePasswordAsync("ann", Token).GetAwaiter().GetResult();
            }
        };

        await _phones.SignInAsync("ann", null, Token);

        var login = (await _phones.SignInAsync("ann", null, Token))!;
        login.Password.ShouldBe(_pbx.Extensions["900"].Password);
    }

    [Fact]
    public async Task A_claim_during_a_removal_does_not_bring_the_agent_back()
    {
        await _phones.ProvideAsync("ann", "Ann", Token);
        _store.BeforeWrite = what =>
        {
            if (what == "sign-in")
            {
                _store.BeforeWrite = null;
                _phones.RemoveAsync("ann", Token).GetAwaiter().GetResult();
            }
        };

        (await _phones.ClaimAsync("ann", "id", Token)).ShouldBeFalse();

        _store.Phones.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Ann Lee", "Ann Lee")]
    [InlineData("José Núñez", "Jose Nunez")]
    [InlineData("Zoë O'Brien-Smith", "Zoe O'Brien-Smith")]
    [InlineData("Ann Lee (Sales) <ann@example.com>", "Ann Lee Sales ann example.com")]
    [InlineData("李", "Agent")]
    [InlineData("  ", "Agent")]
    [InlineData("An extraordinarily long display name for one agent", "An extraordinarily long display name for")]
    public void A_name_is_made_one_the_PBX_takes(string name, string expected) =>
        AgentPhones.PbxName(name).ShouldBe(expected);
}
