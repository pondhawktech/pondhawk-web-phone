// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Pondhawk.Phone;
using Pondhawk.Phone.Blazor;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.Demo;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");

// serve.mjs supplies the login from a private file. Without it, the far end is simulated. Served by
// Pondhawk.Phone.Demo.Server, the app's server gives the signed-in user's login, as in a real app.
var address = new Uri(builder.HostEnvironment.BaseAddress);
var provisioned = await IsProvisionedAsync(address);
var login = provisioned ? null : await LoadLoginAsync(address);
var simulated = login is null && !provisioned;

// The whole phone. The agent tells the other person, and then presses Record. An app whose callers hear an
// announcement first can record those calls from the start, with StartsByItself.
builder.Services.AddWebPhone("phone/", phone =>
{
    phone.Simulate = simulated;
    phone.LoginSource = login is null ? null : _ => new DemoLogin(login);
    phone.Calls = new CoordinatorOptions
    {
        Recording = new RecordingPolicy
        {
            Enabled = true,
            StartsByItself = call => login is { RecordIncoming: true } && call.Direction == CallDirection.Incoming,
        },
    };
});

// The app's call history: a listener of the phone's events.
builder.Services.AddSingleton<CallLog>();
builder.Services.AddSingleton<IPhoneListener>(services => services.GetRequiredService<CallLog>());

builder.Services.AddSingleton(services => new Recordings(
    services.GetRequiredService<IPhoneClient>(),
    services.GetRequiredService<IJSRuntime>(),
    new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) },
    simulated));

var app = builder.Build();
await app.Services.GetRequiredService<Recordings>().StartAsync();
await app.RunAsync();

static async Task<Login?> LoadLoginAsync(Uri address)
{
    using var http = new HttpClient { BaseAddress = address };
    using var response = await http.GetAsync("phone-login.json");
    return response is { IsSuccessStatusCode: true, Content.Headers.ContentType.MediaType: "application/json" }
        ? await response.Content.ReadFromJsonAsync(LoginJson.Default.Login)
        : null;
}

static async Task<bool> IsProvisionedAsync(Uri address)
{
    using var http = new HttpClient { BaseAddress = address };
    using var response = await http.GetAsync("demo-server.json");
    return response is { IsSuccessStatusCode: true, Content.Headers.ContentType.MediaType: "application/json" };
}

namespace Pondhawk.Phone.Demo
{
    internal sealed record Login(Uri Server, string Domain, string Extension, string Password, bool RecordIncoming);

    /// <summary>
    /// The login from serve.mjs, which has one user and one sign-in. A real app asks its server, which knows who is
    /// signed in and which of their sign-ins is the newest.
    /// </summary>
    internal sealed class DemoLogin(Login login) : IPhoneLoginSource
    {
        public Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PhoneLogin?>(new PhoneLogin(login.Server, login.Extension, login.Domain, login.Password));

        public Task<bool> IsCurrentAsync(PhoneLogin current, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Login))]
    internal sealed partial class LoginJson : JsonSerializerContext;
}
