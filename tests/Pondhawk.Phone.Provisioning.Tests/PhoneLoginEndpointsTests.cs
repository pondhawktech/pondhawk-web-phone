// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Pondhawk.Phone.Provisioning.Tests;

/// <summary>The browser's phone and the app's server agree, end to end.</summary>
public sealed class PhoneLoginEndpointsTests : IAsyncDisposable
{
    private readonly FakeStore _store = new();
    private readonly FakePbx _pbx = new();
    private WebApplication? _app;

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_phone_gets_its_login_and_learns_when_a_newer_sign_in_takes_over()
    {
        using var http = await StartAsync();
        await _app!.Services.GetRequiredService<AgentPhones>().ProvideAsync("ann", "Ann", Token);
        var source = new HttpPhoneLoginSource(http);

        var first = (await source.GetLoginAsync(Token))!;
        first.Server.ShouldBe(new Uri("wss://pbx.example.test:8089/ws"));
        first.UserName.ShouldBe("900");
        first.Password.ShouldBe(_pbx.Extensions["900"].Password);
        first.DisplayName.ShouldBe("Ann Lee");
        await source.ClaimAsync(first, Token);
        (await source.IsCurrentAsync(first, Token)).ShouldBeTrue();

        var second = (await source.GetLoginAsync(Token))!;
        (await source.IsCurrentAsync(first, Token)).ShouldBeTrue("a second tab that never registers takes nothing");

        await source.ClaimAsync(second, Token);
        (await source.IsCurrentAsync(first, Token)).ShouldBeFalse();
        (await source.IsCurrentAsync(second, Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_user_who_is_not_an_agent_has_no_phone()
    {
        using var http = await StartAsync();
        (await new HttpPhoneLoginSource(http).GetLoginAsync(Token)).ShouldBeNull();
    }

    [Fact]
    public async Task Only_a_signed_in_user_gets_a_login()
    {
        using var http = await StartAsync(signedIn: false);
        using var request = Request();

        (await http.SendAsync(request, Token)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Another_site_cannot_sign_the_phone_in_behind_the_users_back()
    {
        using var http = await StartAsync();
        await _app!.Services.GetRequiredService<AgentPhones>().ProvideAsync("ann", "Ann", Token);
        using var request = Request(header: false);

        var response = await http.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        _store.Phones["ann"].NewestSignIn.ShouldBeNull();
    }

    [Fact]
    public async Task The_login_is_never_cached()
    {
        using var http = await StartAsync();
        await _app!.Services.GetRequiredService<AgentPhones>().ProvideAsync("ann", "Ann", Token);
        using var request = Request();

        var response = await http.SendAsync(request, Token);

        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task When_the_server_cannot_answer_the_phone_is_told_by_an_exception()
    {
        // The phone then goes on registering, rather than stopping because the app's server is down.
        using var http = await StartAsync(signedIn: false);
        var login = new PhoneLogin(new Uri("wss://pbx.example.test/ws"), "900", "pbx.example.test", "x", SignInId: "abc");

        await Should.ThrowAsync<HttpRequestException>(() => new HttpPhoneLoginSource(http).IsCurrentAsync(login, Token));
    }

    private static HttpRequestMessage Request(bool header = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri("phone/sign-in", UriKind.Relative));

        if (header)
        {
            request.Headers.Add(PhoneLoginEndpoints.Header, "1");
        }

        return request;
    }

    private async Task<HttpClient> StartAsync(bool signedIn = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IAgentPhoneStore>(_store);
        builder.Services.AddSingleton<IPbxExtensions>(_pbx);
        builder.Services.AddPhoneProvisioning(options =>
        {
            options.Server = new Uri("wss://pbx.example.test:8089/ws");
            options.Domain = "pbx.example.test";
            options.MasterKeys["k1"] = Fakes.Key;
            options.CurrentMasterKey = "k1";
        });
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestUser>("Test", options => options.ClaimsIssuer = signedIn ? "ann" : null);
        builder.Services.AddAuthorization();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapPhoneLogin();
        await _app.StartAsync(Token);

        var http = _app.GetTestClient();
        http.BaseAddress = new Uri("http://localhost/");
        return http;
    }

    /// <summary>Ann, signed in, when the scheme's issuer names her.</summary>
    private sealed class TestUser(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Options.ClaimsIssuer is null)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var user = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "ann"), new Claim(ClaimTypes.Name, "Ann Lee")], "Test"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, "Test")));
        }
    }
}
