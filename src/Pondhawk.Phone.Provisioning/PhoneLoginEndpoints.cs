// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pondhawk.Phone.Provisioning;

/// <summary>
/// The two addresses the browser's phone calls, for the user who is signed in to the app:
/// <c>POST {prefix}/sign-in</c> gives the login, <c>POST {prefix}/sign-in/{id}/claim</c> makes it the newest once its
/// phone has registered, and <c>GET {prefix}/sign-in/{id}</c> says whether it is still the newest:
/// 404 when the user no longer has an extension, so that the phone is refused by the PBX and stops for that reason.
/// </summary>
/// <remarks>
/// Both need the header <c>X-Pondhawk-Phone: 1</c>. Another site cannot send it, so it cannot sign a user's phone in
/// behind their back, which would make their open phone stop.
/// </remarks>
public static class PhoneLoginEndpoints
{
    /// <summary>The header every request must carry.</summary>
    public const string Header = "X-Pondhawk-Phone";

    /// <summary>Adds the services. The app also adds its <see cref="IAgentPhoneStore"/> and <see cref="IPbxExtensions"/>.</summary>
    public static IServiceCollection AddPhoneProvisioning(
        this IServiceCollection services,
        Action<PhoneProvisioningOptions> configure)
    {
        services.AddOptions<PhoneProvisioningOptions>()
            .Configure(configure)
            .Validate(o => o.Server is { Scheme: "wss" }, "Phone: Server must be the PBX's wss:// address.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Domain), "Phone: Domain must be set.")
            .Validate(o => new PasswordProtector(o.MasterKeys, o.CurrentMasterKey) is not null, "Phone: the master keys are not usable.")
            .ValidateOnStart();
        services.AddSingleton<AgentPhones>();
        return services;
    }

    /// <summary>Maps the two addresses, for signed-in users only.</summary>
    /// <param name="endpoints">The app.</param>
    /// <param name="prefix">Where they go.</param>
    /// <param name="userId">The app's id of the signed-in user. By default the name identifier, or <c>sub</c>.</param>
    /// <param name="displayName">The name other phones show. By default the user's name.</param>
    public static RouteGroupBuilder MapPhoneLogin(
        this IEndpointRouteBuilder endpoints,
        string prefix = "/phone",
        Func<ClaimsPrincipal, string?>? userId = null,
        Func<ClaimsPrincipal, string?>? displayName = null)
    {
        userId ??= user => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        displayName ??= user => user.Identity?.Name;

        var group = endpoints.MapGroup(prefix).RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";

            return http.Request.Headers[Header] != "1"
                ? Results.Problem($"The header {Header}: 1 is missing.", statusCode: StatusCodes.Status400BadRequest)
                : userId(http.User) is null
                    ? Results.Forbid()
                    : await next(context).ConfigureAwait(false);
        });

        group.MapPost("/sign-in", async (HttpContext http, AgentPhones phones, CancellationToken cancellationToken) =>
            await phones.SignInAsync(userId(http.User)!, displayName(http.User), cancellationToken).ConfigureAwait(false) is { } login
                ? Results.Json(login, ProvisioningJson.Default.PhoneLoginResponse)
                : Results.NoContent());

        group.MapPost("/sign-in/{id}/claim", async (string id, HttpContext http, AgentPhones phones, CancellationToken cancellationToken) =>
            await phones.ClaimAsync(userId(http.User)!, id, cancellationToken).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound());

        group.MapGet("/sign-in/{id}", async (string id, HttpContext http, AgentPhones phones, CancellationToken cancellationToken) =>
            await phones.IsNewestAsync(userId(http.User)!, id, cancellationToken).ConfigureAwait(false) is { } newest
                ? Results.Json(new SignInState(newest), ProvisioningJson.Default.SignInState)
                : Results.NotFound());

        return group;
    }
}

/// <summary>Generated, so that the app can be trimmed.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PhoneLoginResponse))]
[JsonSerializable(typeof(SignInState))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(CreateRequest))]
[JsonSerializable(typeof(CreateReply))]
[JsonSerializable(typeof(PasswordRequest))]
[JsonSerializable(typeof(List<ExtensionReply>))]
[JsonSerializable(typeof(ErrorReply))]
internal sealed partial class ProvisioningJson : JsonSerializerContext;
