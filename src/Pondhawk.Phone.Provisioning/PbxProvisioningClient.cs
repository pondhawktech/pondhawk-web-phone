// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime.Credentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Pondhawk.Phone.Provisioning;

/// <summary>Where the PBX's provisioning service is.</summary>
public sealed class PbxServiceOptions
{
    /// <summary>The service, such as <c>https://pbx.example.com:8443/v1/</c>.</summary>
    public Uri? Address { get; set; }

    /// <summary>The PBX's server id, which every proof names: its name, such as <c>pbx.example.com</c>.</summary>
    public string ServerId { get; set; } = "";

    /// <summary>The AWS region of the PBX, such as <c>us-east-1</c>.</summary>
    public string Region { get; set; } = "";
}

/// <summary>
/// The PBX's provisioning service, called with a proof of the server's AWS role (see the service's README in
/// pondhawk-pbx). The role's credentials are found as the AWS SDK finds them: on EC2, the instance's role.
/// </summary>
internal sealed class PbxProvisioningClient : IPbxExtensions
{
    private readonly HttpClient _http;
    private readonly PbxServiceOptions _options;
    private readonly Func<CancellationToken, Task<AwsCredentials>> _credentials;
    private readonly TimeProvider _time;

    public PbxProvisioningClient(HttpClient http, IOptions<PbxServiceOptions> options)
        : this(http, options.Value, RoleCredentialsAsync, TimeProvider.System)
    {
    }

    internal PbxProvisioningClient(
        HttpClient http,
        PbxServiceOptions options,
        Func<CancellationToken, Task<AwsCredentials>> credentials,
        TimeProvider time)
    {
        _http = http;
        _options = options;
        _credentials = credentials;
        _time = time;
    }

    public async Task<string> CreateAsync(NewExtension extension, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(extension);
        using var response = await SendAsync(
            HttpMethod.Post,
            "extensions",
            Json(new CreateRequest(extension.DisplayName, extension.Password), ProvisioningJson.Default.CreateRequest),
            cancellationToken).ConfigureAwait(false);

        var created = await response.Content.ReadFromJsonAsync(ProvisioningJson.Default.CreateReply, cancellationToken)
            .ConfigureAwait(false);
        return created?.Number ?? throw new PbxProvisioningException(PbxRefusal.Unknown, "The PBX gave no number.");
    }

    public async Task DeleteAsync(string extension, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"extensions/{Number(extension)}", null, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ChangePasswordAsync(string extension, string password, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            HttpMethod.Put,
            $"extensions/{Number(extension)}/password",
            Json(new PasswordRequest(password), ProvisioningJson.Default.PasswordRequest),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "extensions", null, cancellationToken).ConfigureAwait(false);
        var listed = await response.Content.ReadFromJsonAsync(ProvisioningJson.Default.ListExtensionReply, cancellationToken)
            .ConfigureAwait(false);
        return [.. (listed ?? []).Select(e => e.Number)];
    }

    // With its length: the service reads exactly Content-Length bytes, so a chunked body would arrive empty.
    private static ByteArrayContent Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        var content = new ByteArrayContent(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, type));
        content.Headers.ContentType = new("application/json");
        return content;
    }

    // "…/v1" and "…/v1/" both mean the service: without the slash, a relative path would replace "v1".
    internal static Uri BaseAddress(Uri? address) =>
        address is null ? throw new InvalidOperationException("PbxServiceOptions.Address is not set.")
        : address.AbsoluteUri.EndsWith('/') ? address
        : new Uri(address.AbsoluteUri + "/");

    private static string Number(string extension) =>
        extension.All(char.IsAsciiDigit) && extension.Length is > 0 and < 10
            ? extension
            : throw new ArgumentException($"'{extension}' is not an extension number.", nameof(extension));

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        var address = BaseAddress(_options.Address);
        var credentials = await _credentials(cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(method, new Uri(address, path)) { Content = content };
        request.Headers.TryAddWithoutValidation(
            "Authorization", StsProof.Create(credentials, _options.Region, _options.ServerId, _time.GetUtcNow()));

        HttpResponseMessage response;

        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new PbxProvisioningException(PbxRefusal.Unavailable, "The PBX's provisioning service cannot be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The client's own timeout. The PBX may still finish the change.
            throw new PbxProvisioningException(PbxRefusal.Unavailable, "The PBX's provisioning service did not answer in time.", exception);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            var reason = (response.StatusCode, error?.Error) switch
            {
                (HttpStatusCode.NotFound, _) => PbxRefusal.NotFound,
                (HttpStatusCode.Conflict, "range_full") => PbxRefusal.RangeFull,
                (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, _) => PbxRefusal.Forbidden,
                (HttpStatusCode.ServiceUnavailable, "reload_failed" or "unavailable") => PbxRefusal.Unavailable,
                (HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable, _) => PbxRefusal.Invalid,
                _ => PbxRefusal.Unknown,
            };

            throw new PbxProvisioningException(
                reason,
                $"The PBX refused: {(int)response.StatusCode} {error?.Error} {error?.Message}".TrimEnd());
        }
    }

    private static async Task<ErrorReply?> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(ProvisioningJson.Default.ErrorReply, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static async Task<AwsCredentials> RoleCredentialsAsync(CancellationToken cancellationToken)
    {
        var found = await DefaultAWSCredentialsIdentityResolver.GetCredentialsAsync().ConfigureAwait(false);
        var credentials = await found.GetCredentialsAsync().ConfigureAwait(false);
        return new AwsCredentials(credentials.AccessKey, credentials.SecretKey, credentials.UseToken ? credentials.Token : null);
    }
}

/// <summary>Adds the client of the PBX's provisioning service as the app's <see cref="IPbxExtensions"/>.</summary>
public static class PbxProvisioningServices
{
    /// <summary>Adds the client.</summary>
    public static IServiceCollection AddPbxProvisioningService(
        this IServiceCollection services,
        Action<PbxServiceOptions> configure)
    {
        services.AddOptions<PbxServiceOptions>()
            .Configure(configure)
            .Validate(o => o.Address is { Scheme: "https" }, "Pbx: Address must be the service's https address.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ServerId) && !string.IsNullOrWhiteSpace(o.Region), "Pbx: ServerId and Region must be set.")
            .ValidateOnStart();

        // A change takes about 4 s; past 30 s the PBX is in trouble.
        services.AddHttpClient<IPbxExtensions, PbxProvisioningClient>(http => http.Timeout = TimeSpan.FromSeconds(30));
        return services;
    }
}

internal sealed record CreateRequest(string Name, string Password)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"CreateRequest {{ Name = {Name}, Password = *** }}";
}

internal sealed record CreateReply(string Number);

internal sealed record PasswordRequest(string Password)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => "PasswordRequest { Password = *** }";
}

internal sealed record ExtensionReply(string Number, string? Name);

internal sealed record ErrorReply(string? Error, string? Message);
