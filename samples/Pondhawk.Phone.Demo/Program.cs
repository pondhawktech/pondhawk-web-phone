// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Pondhawk.Phone;
using Pondhawk.Phone.Blazor;
using Pondhawk.Phone.Core;
using Pondhawk.Phone.Demo;
using Pondhawk.Phone.InProcess;
using Pondhawk.Phone.Simulation;
using Pondhawk.Phone.WebRtc;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.Services.AddPhoneUi();

// serve.mjs supplies the login from a private file. Without it, the far end is simulated. Served by
// Pondhawk.Phone.Demo.Server, the app's server gives the signed-in user's login, as in a real app.
var address = new Uri(builder.HostEnvironment.BaseAddress);
var provisioned = await IsProvisionedAsync(address);
var login = provisioned ? null : await LoadLoginAsync(address);

// The agent tells the other person, and then presses Record. An app whose callers hear an announcement first can
// record those calls from the start, with StartsByItself.
var options = new InProcessPhoneClientOptions
{
    Coordinator = new CoordinatorOptions
    {
        Recording = new RecordingPolicy
        {
            Enabled = true,
            StartsByItself = call => login is { RecordIncoming: true } && call.Direction == CallDirection.Incoming,
        }
    },
};

if (login is null && !provisioned)
{
    builder.Services.AddSingleton(new SimulationPhoneProvider(new SimulationOptions { RecordsCalls = true }));
    builder.Services.AddSingleton<IPhoneClient>(services =>
        new InProcessPhoneClient(services.GetRequiredService<SimulationPhoneProvider>(), options));
}
else
{
    builder.Services.AddSingleton<IPhoneClient>(services => new InProcessPhoneClient(new WebRtcPhoneProvider(
        services.GetRequiredService<IJSRuntime>(), new WebRtcPhoneOptions()), options));
}

builder.Services.AddSingleton(services => new Recordings(
    services.GetRequiredService<IPhoneClient>(),
    services.GetRequiredService<IJSRuntime>(),
    new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) },
    simulated: login is null && !provisioned));

// One sign-in for the app. The phone's user interface finds it, and offers "Use the phone here" and "Try again".
builder.Services.AddSingleton(services => new PhoneSignIn(
    services.GetRequiredService<IPhoneClient>(),
    provisioned ? new HttpPhoneLoginSource(new HttpClient { BaseAddress = address }) : new DemoLogin(login)));

var app = builder.Build();
await app.Services.GetRequiredService<Recordings>().StartAsync();
_ = StartPhoneAsync(app.Services.GetRequiredService<IPhoneClient>(), app.Services.GetRequiredService<PhoneSignIn>());
await app.RunAsync();

static async Task<Login?> LoadLoginAsync(Uri address)
{
    using var http = new HttpClient { BaseAddress = address };
    using var response = await http.GetAsync("phone-login.json");
    return response is { IsSuccessStatusCode: true, Content.Headers.ContentType.MediaType: "application/json" }
        ? await response.Content.ReadFromJsonAsync(LoginJson.Default.Login)
        : null;
}

// In the background, so the app can be used before the phone is ready. The phone shows its own state.
static async Task StartPhoneAsync(IPhoneClient phone, PhoneSignIn signIn)
{
    await phone.ConnectAsync();
    await signIn.StartAsync();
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
    internal sealed class DemoLogin(Login? login) : IPhoneLoginSource
    {
        public Task<PhoneLogin?> GetLoginAsync(CancellationToken cancellationToken) => Task.FromResult<PhoneLogin?>(
            login is null
                ? new PhoneLogin(new Uri("wss://simulated.invalid/ws"), "110", "simulated", "none")
                : new PhoneLogin(login.Server, login.Extension, login.Domain, login.Password));

        public Task<bool> IsCurrentAsync(PhoneLogin current, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Login))]
    internal sealed partial class LoginJson : JsonSerializerContext;
}
