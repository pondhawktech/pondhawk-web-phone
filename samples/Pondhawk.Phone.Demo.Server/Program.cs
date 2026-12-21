// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

// The demo, served by an app server that gives agents extensions on the PBX, as a real app does.
//   dotnet publish ../Pondhawk.Phone.Demo -c Release && dotnet run
// It needs AWS credentials of a role the PBX's provisioning service accepts: for the test range, the role
// pondhawk-pbx-provisioning-test (see check.mjs in the demo). It serves this computer only.
//
// Not like a real app: anyone at this computer can sign in as anyone (/demo/sign-in-as/{user}), and the
// /demo/agents addresses, which make and remove agents, have no sign-in at all. They are for the checks. Only
// localhost is answered, and /demo/agents and /demo/extensions need the header X-Pondhawk-Phone, so that another
// web page open in the browser cannot use them.

using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.FileProviders;
using Pondhawk.Phone.Provisioning;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenLocalhost(builder.Configuration.GetValue("Port", 5199)));

builder.Services.AddSingleton<IAgentPhoneStore, MemoryStore>();
builder.Services.AddPhoneProvisioning(options =>
{
    options.Server = builder.Configuration.GetValue<Uri>("Phone:Server");
    options.Domain = builder.Configuration["Phone:Domain"] ?? "";

    // A real app gets its master keys from settings: under Pondhawk One, mission secrets (Phone:MasterKeys:<id>,
    // Phone:CurrentMasterKey). The demo keeps its agents in memory, so a new key at each start will do.
    options.MasterKeys["demo"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    options.CurrentMasterKey = "demo";
});
builder.Services.AddPbxProvisioningService(options => builder.Configuration.GetSection("Pbx").Bind(options));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
    cookie.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; });
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapPhoneLogin(displayName: user => $"Demo {user.Identity?.Name}");

app.MapGet("/demo/sign-in-as/{user}", async (string user, HttpContext http) =>
{
    var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user), new Claim(ClaimTypes.Name, user)], "Demo");
    await http.SignInAsync(new ClaimsPrincipal(identity));
    return Results.Redirect("/");
});

var admin = app.MapGroup("/demo").AddEndpointFilter(async (context, next) =>
    context.HttpContext.Request.Headers.ContainsKey(PhoneLoginEndpoints.Header) ? await next(context) : Results.BadRequest());
var agents = admin.MapGroup("/agents/{user}");
agents.MapPost("/", async (string user, AgentPhones phones) => Results.Ok(new { (await phones.ProvideAsync(user, $"Demo {user}")).Extension }));
agents.MapDelete("/", async (string user, AgentPhones phones) => { await phones.RemoveAsync(user); return Results.NoContent(); });
agents.MapPut("/password", async (string user, AgentPhones phones) =>
    await phones.ChangePasswordAsync(user) ? Results.NoContent() : Results.NotFound());

admin.MapGet("/extensions", async (IPbxExtensions pbx) => Results.Ok(await pbx.ListAsync(CancellationToken.None)));
admin.MapDelete("/extensions/{number}", async (string number, IPbxExtensions pbx) =>
{
    await pbx.DeleteAsync(number, CancellationToken.None);
    return Results.NoContent();
});

// A refusal from the PBX, as the checks expect to see it.
app.Use(async (http, next) =>
{
    try
    {
        await next(http);
    }
    catch (PbxProvisioningException exception)
    {
        http.Response.StatusCode = exception.Reason switch
        {
            PbxRefusal.NotFound => 404,
            PbxRefusal.RangeFull => 409,
            PbxRefusal.Unavailable => 503,
            _ => 502,
        };
        await http.Response.WriteAsJsonAsync(new { reason = exception.Reason.ToString(), exception.Message });
    }
});

// The demo app. It asks for demo-server.json to learn that its login comes from here.
app.MapGet("/demo-server.json", () => Results.Json(new { provisioned = true }));
app.MapMethods("/recordings/{**path}", ["HEAD", "GET"], () => Results.NoContent());
var files = new PhysicalFileProvider(Path.GetFullPath(
    builder.Configuration["DemoFiles"] ?? Path.Combine(builder.Environment.ContentRootPath, "../Pondhawk.Phone.Demo/bin/Release/net10.0/publish/wwwroot")));
app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ServeUnknownFileTypes = true });
app.MapFallback(() => Results.File(files.GetFileInfo("index.html").CreateReadStream(), "text/html"));

app.Run();

/// <summary>Kept in memory: a real app keeps it in its database, with a unique key on the user.</summary>
internal sealed class MemoryStore : IAgentPhoneStore
{
    private readonly ConcurrentDictionary<string, AgentPhone> _phones = new(StringComparer.Ordinal);

    public Task<AgentPhone?> FindAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(_phones.GetValueOrDefault(userId));

    public Task<bool> AddAsync(AgentPhone phone, CancellationToken cancellationToken) =>
        Task.FromResult(_phones.TryAdd(phone.UserId, phone));

    public Task<bool> SetNewestSignInAsync(string userId, string signInId, CancellationToken cancellationToken) =>
        Task.FromResult(_phones.TryGetValue(userId, out var phone)
            && _phones.TryUpdate(userId, phone with { NewestSignIn = signInId }, phone));

    public Task<bool> ReplacePasswordAsync(string userId, string expected, string protectedPassword, CancellationToken cancellationToken) =>
        Task.FromResult(_phones.TryGetValue(userId, out var phone)
            && phone.ProtectedPassword == expected
            && _phones.TryUpdate(userId, phone with { ProtectedPassword = protectedPassword }, phone));

    public Task DeleteAsync(string userId, CancellationToken cancellationToken)
    {
        _phones.TryRemove(userId, out _);
        return Task.CompletedTask;
    }
}
