// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Pondhawk.Phone.Provisioning.Tests;

public sealed class PasswordProtectorTests
{
    private static PasswordProtector Protector(string current, params string[] others)
    {
        var options = Fakes.Options(current, others);
        return new PasswordProtector(options.MasterKeys, options.CurrentMasterKey);
    }

    [Fact]
    public void A_password_comes_back_and_names_its_key()
    {
        var protector = Protector("k1");
        var stored = protector.Protect("Secret123");

        stored.ShouldStartWith("v1.k1.");
        stored.ShouldNotContain("Secret123");
        protector.Unprotect(stored).ShouldBe("Secret123");
        protector.Protect("Secret123").ShouldNotBe(stored, "each value has its own nonce");
    }

    [Fact]
    public void An_altered_value_is_refused()
    {
        var protector = Protector("k1");
        var stored = protector.Protect("Secret123");
        var bytes = Convert.FromBase64String(stored[6..]);
        bytes[^1] ^= 1;

        Should.Throw<CryptographicException>(() => protector.Unprotect("v1.k1." + Convert.ToBase64String(bytes)));
        Should.Throw<CryptographicException>(() => protector.Unprotect("v1.k1.not base64"));
        Should.Throw<CryptographicException>(() => protector.Unprotect("plain"));
    }

    [Fact]
    public void A_value_cannot_be_moved_to_another_key_id()
    {
        var protector = Protector("k1", "k2");
        var stored = protector.Protect("Secret123");

        Should.Throw<CryptographicException>(() => protector.Unprotect("v1.k2." + stored[6..]));
    }

    [Fact]
    public void Values_under_an_older_key_stay_readable_and_a_retired_key_is_named()
    {
        var old = Protector("k1").Protect("Secret123");

        var rotated = Protector("k2", "k1");
        rotated.Unprotect(old).ShouldBe("Secret123");
        rotated.IsUnderCurrentKey(old).ShouldBeFalse();
        rotated.IsUnderCurrentKey(rotated.Protect("x")).ShouldBeTrue();

        Should.Throw<CryptographicException>(() => Protector("k2").Unprotect(old)).Message.ShouldContain("'k1'");
    }

    [Theory]
    [InlineData(null, "MasterKeys and Phone:CurrentMasterKey are not set")]
    [InlineData("k9", "'k9', which is not among")]
    public void Missing_keys_stop_the_server(string? current, string message)
    {
        var options = Fakes.Options();
        options.CurrentMasterKey = current;

        Should.Throw<InvalidOperationException>(() => new AgentPhones(new FakeStore(), new FakePbx(), Options.Create(options)))
            .Message.ShouldContain(message);
    }

    [Theory]
    [InlineData("k1", "c2hvcnQ=")]
    [InlineData("k.1", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public void A_bad_key_is_refused_without_showing_it(string id, string key)
    {
        var keys = new Dictionary<string, string> { [id] = key };

        var refused = Should.Throw<InvalidOperationException>(() => new PasswordProtector(keys, id));
        refused.Message.ShouldContain("must be 32 bytes");
        refused.Message.ShouldNotContain(key);
    }
}
