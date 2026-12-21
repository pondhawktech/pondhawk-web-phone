// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Pondhawk.Phone;

/// <summary>
/// Gets the phone login from the app's server, from the addresses <c>Pondhawk.Phone.Provisioning</c> maps:
/// <c>POST {path}sign-in</c>, <c>POST {path}sign-in/{id}/claim</c> and <c>GET {path}sign-in/{id}</c>. The browser's sign-in to the app goes with each request.
/// </summary>
/// <param name="http">A client whose base address is the app's server.</param>
/// <param name="path">Where the addresses are, ending with <c>/</c>.</param>
public sealed class HttpPhoneLoginSource(HttpClient http, string path = "phone/") : IPhoneLoginSource
{
    private const string Header = "X-Pondhawk-Phone";

    /// <inheritdoc />
    public async Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path + "sign-in", UriKind.Relative));
        request.Headers.Add(Header, "1");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync(SignInJson.Default.LoginReply, cancellationToken).ConfigureAwait(false)
            ?? throw new HttpRequestException("The app's server sent no login.");

        return new PhoneLogin(login.Server, login.UserName, login.Domain, login.Password, login.DisplayName, SignInId: login.SignInId);
    }

    /// <inheritdoc />
    public async Task ClaimAsync(PhoneLogin login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);

        if (login.SignInId is null)
        {
            return;
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, new Uri(path + "sign-in/" + Uri.EscapeDataString(login.SignInId) + "/claim", UriKind.Relative));
        request.Headers.Add(Header, "1");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public async Task<bool> IsCurrentAsync(PhoneLogin login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);

        if (login.SignInId is null)
        {
            return true;
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get, new Uri(path + "sign-in/" + Uri.EscapeDataString(login.SignInId), UriKind.Relative));
        request.Headers.Add(Header, "1");
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);

        // Anything else throws, and the phone goes on registering: the app's server being down, the user having signed
        // out of the app, or a 404 because the user has no extension any more, which the PBX then refuses.
        response.EnsureSuccessStatusCode();
        var state = await response.Content.ReadFromJsonAsync(SignInJson.Default.SignInReply, cancellationToken).ConfigureAwait(false);
        return state?.Current ?? true;
    }
}

internal sealed record LoginReply(Uri Server, string UserName, string Domain, string Password, string? DisplayName, string SignInId)
{
    /// <summary>Without the secret, which must never reach a log.</summary>
    public override string ToString() => $"LoginReply {{ Server = {Server}, UserName = {UserName}, Password = *** }}";
}

internal sealed record SignInReply(bool Current);

/// <summary>Generated, because reflection does not survive trimming in a published browser app.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LoginReply))]
[JsonSerializable(typeof(SignInReply))]
internal sealed partial class SignInJson : JsonSerializerContext;
