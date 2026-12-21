// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Pondhawk.Phone.Provisioning.Tests;

/// <summary>The app's server speaks to the PBX's provisioning service as its README says.</summary>
public sealed class PbxProvisioningClientTests : IDisposable
{
    private static readonly AwsCredentials Role = new("ASIAEXAMPLE", "secret", "session-token");

    private readonly Handler _handler = new();
    private readonly HttpClient _http;
    private readonly PbxProvisioningClient _client;

    public PbxProvisioningClientTests()
    {
        _http = new HttpClient(_handler);
        _client = new PbxProvisioningClient(
            _http,
            new PbxServiceOptions { Address = new Uri("https://pbx.example.test:8443/v1/"), ServerId = "pbx.example.test", Region = "us-east-1" },
            _ => Task.FromResult(Role),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero)));
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void The_signature_does_not_change()
    {
        // AWS's own STS accepts this signer: see AWS_accepts_the_signature. This keeps it from changing by accident.
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = "example.amazon.com" };

        var (authorization, date) = SigV4.Sign(
            "GET", "/", headers, "", "us-east-1", "service",
            new AwsCredentials("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", null),
            new DateTimeOffset(2015, 8, 30, 12, 36, 0, TimeSpan.Zero));

        date.ShouldBe("20150830T123600Z");
        authorization.ShouldBe(
            "AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, "
            + "Signature=7ab4567ae243ee168f6bf18206b2b40b61ce08277323168138fa113ed23c538e");
    }

    /// <summary>Sends a signed GetCallerIdentity to AWS, with the AWS credentials of the machine. Read-only.</summary>
    [Fact(Explicit = true)]
    public async Task AWS_accepts_the_signature()
    {
        var found = await Amazon.Runtime.Credentials.DefaultAWSCredentialsIdentityResolver.GetCredentialsAsync();
        var credentials = await found.GetCredentialsAsync();
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["content-type"] = "application/x-www-form-urlencoded; charset=utf-8",
            ["host"] = "sts.us-east-1.amazonaws.com",
            ["x-pondhawk-nonce"] = "a-test-nonce-0123456789",
            ["x-pondhawk-server"] = "pbx.example.test",
        };

        if (credentials.UseToken)
        {
            headers["x-amz-security-token"] = credentials.Token;
        }

        const string body = "Action=GetCallerIdentity&Version=2011-06-15";
        var (authorization, _) = SigV4.Sign(
            "POST", "/", headers, body, "us-east-1", "sts",
            new AwsCredentials(credentials.AccessKey, credentials.SecretKey, credentials.UseToken ? credentials.Token : null),
            DateTimeOffset.UtcNow);

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://sts.us-east-1.amazonaws.com/")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        request.Content.Headers.ContentType!.CharSet = "utf-8";
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        foreach (var (name, value) in headers.Where(h => h.Key is not ("host" or "content-type")))
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var sts = new HttpClient();
        using var response = await sts.SendAsync(request, Token);
        var answer = await response.Content.ReadAsStringAsync(Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, answer.Contains("<Code>", StringComparison.Ordinal) ? answer[answer.IndexOf("<Code>", StringComparison.Ordinal)..] : "");
        answer.ShouldContain("<GetCallerIdentityResult>");
    }

    [Fact]
    public async Task Each_request_carries_its_own_proof_naming_the_server()
    {
        _handler.Answer(HttpStatusCode.Created, """{"number": "900"}""");
        _handler.Answer(HttpStatusCode.Created, """{"number": "901"}""");

        (await _client.CreateAsync(new NewExtension("Ann Lee", "p"), Token)).ShouldBe("900");
        (await _client.CreateAsync(new NewExtension("Bob", "p"), Token)).ShouldBe("901");

        var proofs = _handler.Requests.Select(r => Proof(r.Authorization)).ToList();
        proofs[0]["X-Pondhawk-Server"].ShouldBe("pbx.example.test");
        proofs[0]["X-Amz-Date"].ShouldBe("20261221T150000Z");
        proofs[0]["X-Amz-Security-Token"].ShouldBe("session-token");
        proofs[0]["X-Pondhawk-Nonce"].ShouldNotBe(proofs[1]["X-Pondhawk-Nonce"], "two proofs in the same second must differ");
        proofs[0]["X-Pondhawk-Nonce"].ShouldMatch("^[A-Za-z0-9-]{16,64}$");
        proofs[0]["Authorization"].ShouldContain("/us-east-1/sts/aws4_request");
        proofs[0]["Authorization"].ShouldContain(
            "SignedHeaders=content-type;host;x-amz-date;x-amz-security-token;x-pondhawk-nonce;x-pondhawk-server");
        proofs[0]["Authorization"].ShouldNotContain("secret");

        _handler.Requests[0].Method.ShouldBe("POST https://pbx.example.test:8443/v1/extensions");
        _handler.Requests[0].Length.ShouldBe(_handler.Requests[0].Body.Length, "the service reads exactly Content-Length bytes");
        JsonDocument.Parse(_handler.Requests[0].Body).RootElement.GetProperty("name").GetString().ShouldBe("Ann Lee");
    }

    [Fact]
    public async Task Each_request_goes_where_the_README_says()
    {
        _handler.Answer(HttpStatusCode.NoContent);
        _handler.Answer(HttpStatusCode.NoContent);
        _handler.Answer(HttpStatusCode.OK, """[{"number": "900", "name": "Ann"}, {"number": "901", "name": "Bob"}]""");

        await _client.ChangePasswordAsync("900", "new", Token);
        await _client.DeleteAsync("900", Token);
        (await _client.ListAsync(Token)).ShouldBe(["900", "901"]);

        _handler.Requests.Select(r => r.Method).ShouldBe([
            "PUT https://pbx.example.test:8443/v1/extensions/900/password",
            "DELETE https://pbx.example.test:8443/v1/extensions/900",
            "GET https://pbx.example.test:8443/v1/extensions"]);
        JsonDocument.Parse(_handler.Requests[0].Body).RootElement.GetProperty("password").GetString().ShouldBe("new");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "range_full", PbxRefusal.RangeFull)]
    [InlineData(HttpStatusCode.NotFound, "not_found", PbxRefusal.NotFound)]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", PbxRefusal.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized, "unauthenticated", PbxRefusal.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "reload_failed", PbxRefusal.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable", PbxRefusal.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "not_ready", PbxRefusal.Invalid)]
    [InlineData(HttpStatusCode.Conflict, "number_taken", PbxRefusal.Invalid)]
    [InlineData(HttpStatusCode.BadRequest, "bad_request", PbxRefusal.Invalid)]
    public async Task A_refusal_says_why(HttpStatusCode status, string error, PbxRefusal expected)
    {
        _handler.Answer(status, $$"""{"error": "{{error}}", "message": "because"}""");

        var refused = await Should.ThrowAsync<PbxProvisioningException>(() => _client.CreateAsync(new NewExtension("Ann", "p"), Token));

        refused.Reason.ShouldBe(expected);
        refused.Message.ShouldContain(error);
    }

    [Fact]
    public async Task A_service_that_cannot_be_reached_is_worth_trying_again()
    {
        _handler.Fail = true;

        var refused = await Should.ThrowAsync<PbxProvisioningException>(() => _client.ListAsync(Token));

        refused.Reason.ShouldBe(PbxRefusal.Unavailable);
    }

    [Fact]
    public async Task A_service_that_does_not_answer_in_time_is_worth_trying_again()
    {
        _handler.Slow = true;

        (await Should.ThrowAsync<PbxProvisioningException>(() => _client.ListAsync(Token))).Reason.ShouldBe(PbxRefusal.Unavailable);
    }

    [Theory]
    [InlineData("https://pbx.example.test:8443/v1")]
    [InlineData("https://pbx.example.test:8443/v1/")]
    public void The_address_works_with_or_without_its_last_slash(string address) =>
        new Uri(PbxProvisioningClient.BaseAddress(new Uri(address)), "extensions").AbsoluteUri
            .ShouldBe("https://pbx.example.test:8443/v1/extensions");

    [Fact]
    public void Secrets_never_reach_a_log_through_ToString()
    {
        Role.ToString().ShouldNotContain(Role.SecretKey);
        new NewExtension("Ann", "Secret123").ToString().ShouldNotContain("Secret123");
        new AgentPhone("ann", "900", "v1.k1.cipher").ToString().ShouldNotContain("cipher");
        new PhoneLoginResponse(new Uri("wss://x/ws"), "900", "x", "Secret123", null, "id").ToString().ShouldNotContain("Secret123");
        new PhoneLogin(new Uri("wss://x/ws"), "900", "x", "Secret123").ToString().ShouldNotContain("Secret123");
    }

    [Fact]
    public void A_server_with_unusable_settings_does_not_start()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddPbxProvisioningService(o => o.Address = new Uri("http://pbx.example.test:8443/v1/"));
        services.AddPhoneProvisioning(o => o.Server = new Uri("ws://pbx.example.test:8089/ws"));
        using var provider = services.BuildServiceProvider();

        var pbx = Should.Throw<Microsoft.Extensions.Options.OptionsValidationException>(
            () => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PbxServiceOptions>>().Value);
        pbx.Message.ShouldContain("https");
        Should.Throw<Exception>(() => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PhoneProvisioningOptions>>().Value)
            .Message.ShouldContain("Phone");
    }

    [Fact]
    public async Task Only_a_number_goes_into_an_address()
    {
        await Should.ThrowAsync<ArgumentException>(() => _client.DeleteAsync("../110", Token));
        _handler.Requests.ShouldBeEmpty();
    }

    private static Dictionary<string, string> Proof(string authorization)
    {
        authorization.ShouldStartWith("Pondhawk-STS ");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(Convert.FromBase64String(authorization["Pondhawk-STS ".Length..]))!;
    }

    private sealed record Sent(string Method, string Authorization, string Body, long? Length);

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _answers = new();

        public List<Sent> Requests { get; } = [];

        public bool Fail { get; set; }

        public bool Slow { get; set; }

        public void Answer(HttpStatusCode status, string? json = null) => _answers.Enqueue(new HttpResponseMessage(status)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
        });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new HttpRequestException("Connection refused");
            }

            if (Slow)
            {
                // What HttpClient throws when its own timeout passes.
                throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");
            }

            Requests.Add(new Sent(
                $"{request.Method} {request.RequestUri}",
                request.Headers.GetValues("Authorization").Single(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Content?.Headers.ContentLength));
            return _answers.Dequeue();
        }
    }
}
