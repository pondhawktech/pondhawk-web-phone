<p align="center">
  <img src="pht-small-logo.png" alt="Pondhawk Web Phone" width="120" />
</p>

<h1 align="center">Pondhawk Web Phone</h1>

<p align="center">
  A softphone for Blazor WebAssembly apps: calls in the browser over WebRTC, with a ready-made user interface or your own.
</p>

<p align="center">
  <a href="https://github.com/pondhawktech/pondhawk-web-phone/actions/workflows/build.yml"><img src="https://github.com/pondhawktech/pondhawk-web-phone/actions/workflows/build.yml/badge.svg" alt="Build" /></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512bd4" alt=".NET 10" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT License" /></a>
  <a href="https://www.nuget.org/packages/Pondhawk.Phone"><img src="https://img.shields.io/nuget/v/Pondhawk.Phone?label=Phone" alt="Pondhawk.Phone on NuGet" /></a>
  <a href="https://www.nuget.org/packages/Pondhawk.Phone.Blazor"><img src="https://img.shields.io/nuget/v/Pondhawk.Phone.Blazor?label=Phone.Blazor" alt="Pondhawk.Phone.Blazor on NuGet" /></a>
  <a href="https://www.nuget.org/packages/Pondhawk.Phone.Provisioning"><img src="https://img.shields.io/nuget/v/Pondhawk.Phone.Provisioning?label=Phone.Provisioning" alt="Pondhawk.Phone.Provisioning on NuGet" /></a>
</p>

It makes and takes calls through the Pondhawk PBX (FreePBX in AWS). Agents get two lines, hold, mute, a keypad, blind
and attended transfer, device selection, click-to-call, do not disturb, wrap-up and call recording.

| Package | What it is | Who adds it |
|---|---|---|
| `Pondhawk.Phone` | The calls: WebRTC, the call rules, the API, the call history events and a simulator | Every app (it comes with `Pondhawk.Phone.Blazor`) |
| `Pondhawk.Phone.Blazor` | The ready-made user interface: a floating phone, click-to-call links | Apps that use the ready-made phone |
| `Pondhawk.Phone.Provisioning` | For the app's ASP.NET Core server: gives each agent an extension and serves the phone's login | The app's server |

The phone keeps no database and sends nothing to the app's server. It tells the app what happens, and the app keeps
what it wants.

**Contents**

1. [Before you start](#before-you-start)
2. [Add the phone to a Blazor app](#add-the-phone-to-a-blazor-app)
3. [Give the phone its login](#give-the-phone-its-login)
4. [Keep call history](#keep-call-history)
5. [Build your own user interface](#build-your-own-user-interface)
6. [Build and publish this repository](#build-and-publish-this-repository)

More: [the demo](samples/Pondhawk.Phone.Demo/README.md) ·
[wrap-up and recording](docs/call-center-plan.md) · [provisioning](docs/provisioning-plan.md) ·
[call history](docs/call-history-plan.md) · [design and rules](docs/design.md)

## Before you start

- **.NET 10** and a **Blazor WebAssembly** app. The phone runs in the browser; Blazor Server is not supported.
- **The page is served over HTTPS** (or from `localhost`). Browsers give the microphone only to secure pages.
- **The browser can reach the PBX.** The PBX's WebSocket address is on the Pondhawk VPN.
- **A current Chrome or Edge.** The phone is tested in Chrome.
- **One phone per agent.** A second computer that signs in takes the calls; the first says "In use on another
  computer" and offers to take them back.

## Add the phone to a Blazor app

### 1. Add the package

```sh
dotnet add package Pondhawk.Phone.Blazor
```

### 2. Register the phone

In the WebAssembly app's `Program.cs`:

```csharp
using Pondhawk.Phone;
using Pondhawk.Phone.Blazor;
using Pondhawk.Phone.Core;        // CoordinatorOptions and the call rules

builder.Services.AddWebPhone("phone/");
```

`phone/` is the path, relative to the app's base address, where the app's server serves the phone's login (see
[Give the phone its login](#give-the-phone-its-login)). Nothing else is needed: the phone's script, sounds and
stylesheet come with the package.

`AddWebPhone` takes options:

```csharp
builder.Services.AddWebPhone("phone/", phone =>
{
    // The call rules. Wrap-up is on at 60 seconds and recording is off unless you say otherwise.
    phone.Calls = new CoordinatorOptions
    {
        WrapUp = new WrapUpPolicy { Duration = TimeSpan.FromSeconds(90) },
        Recording = new RecordingPolicy { Enabled = true },
    };

    // A simulated phone with no PBX, for building and testing the app (see step 6).
    phone.Simulate = builder.HostEnvironment.IsDevelopment();
});
```

| Option | Default | What it does |
|---|---|---|
| `Calls` | wrap-up 60 s, recording off | The call rules: wrap-up, recording, do not disturb, time limits. See [docs/call-center-plan.md](docs/call-center-plan.md). |
| `Simulate` | `false` | A simulated phone. Calls are driven by the `PhoneSimulator` service. |
| `LoginSource` | `HttpPhoneLoginSource` at the path given | Where the phone gets its login, when the app's server is not built with `Pondhawk.Phone.Provisioning`. |
| `ConnectionCheckInterval` | 1 minute | How often an idle phone checks that the PBX still has it. |

### 3. Put the phone in the layout

Put `<SoftPhone />` in the main layout, outside `@Body`, so that calls go on while the pages change:

```razor
@inherits LayoutComponentBase
@inject NavigationManager Navigation

<nav>…</nav>
<main>@Body</main>

<SoftPhone Shortcuts="PhoneShortcuts.Default"
           NotifyCalls="true"
           OnCallAnswered="@(call => Navigation.NavigateTo($"customers/by-phone/{call.RemoteParty.Number}"))" />
```

The phone starts when `SoftPhone` is first shown. It floats in the bottom-right corner, closed to a button until a call
comes in.

| Parameter | Default | What it does |
|---|---|---|
| `OnCallAnswered` | — | Raised when the agent answers an incoming call. The place for a screen-pop: open the caller's record. |
| `OnIncomingCall` | — | Raised when a call starts to ring, also during another call. Don't navigate here: the agent may be on another call's page. |
| `Shortcuts` | none | Keys for answer, hang up, mute and hold, from anywhere in the app. `PhoneShortcuts.Default` is Alt+Shift+A, X, M and H. |
| `NotifyCalls` | `false` | Shows a browser notification for a call that rings while the app's tab is hidden. The browser asks the agent once, the first time they click in the phone. |
| `Floating` | `true` | `false` puts the phone in the page where you place it, instead of the corner. |

Your own keys: `new PhoneShortcuts(Answer: "Ctrl+Alt+A", HangUp: "Ctrl+Alt+X", Mute: null, Hold: null)`. A `null`
key is off. Letters and digits are matched by their place on the keyboard, so the keys work on any layout.

### 4. Call from any page

```razor
<PhoneLink Number="@customer.Phone" />                       @* the number, as a link that calls it *@
<PhoneLink Number="@customer.Phone">Call @customer.Name</PhoneLink>
```

Or from code:

```csharp
@inject PhoneUi PhoneUi

private async Task CallCustomerAsync() => await PhoneUi.CallAsync(customer.Phone);
```

`CallAsync` opens the phone, holds a call in progress, and places the call. It returns `false`, and the phone says
why, when the number is empty or the phone refused the call.

### 5. Match the app's look

- **With Telerik UI for Blazor**, the phone takes the theme's colors, corners, font and size, light or dark, with
  nothing to set up.
- **Without Telerik**, it uses its own colors and the app's font. Dark mode follows the app's `color-scheme`.
- To change anything, set the `--phone-*` CSS variables (listed at the top of
  `src/Pondhawk.Phone.Blazor/wwwroot/phone.css`) on `.pondhawk-phone`.
- The phone floats above Telerik windows, so a call can be answered while one is open (`--phone-z-index`).

### 6. Develop without a PBX

With `phone.Simulate = true`, the phone signs in at once and calls are made up. Inject `PhoneSimulator` to act for the
other person, for example on a developer-only page:

```razor
@inject PhoneSimulator Simulator

<button @onclick='() => Simulator.CallIn("+18135550100")'>A customer calls</button>
<button @onclick="() => Simulator.Answer()">They answer</button>
<button @onclick="() => Simulator.HangUp()">They hang up</button>
```

`Answer` and `HangUp` act on the newest call, or on the call with the number given. Simulated calls report a made-up
audio quality, so call history can be built and tested too.

## Give the phone its login

The phone never keeps a password. Each time it starts, it asks the app's server for the signed-in user's extension and
password. The server gives each agent an extension on the PBX the first time, keeps the password encrypted in the
app's database, and remembers the newest sign-in so that two computers don't take turns with the calls.

### On an ASP.NET Core server

Add `Pondhawk.Phone.Provisioning` to the server, then:

```csharp
// The app's own database table of agents' phones. See "The store" below.
builder.Services.AddScoped<IAgentPhoneStore, EfAgentPhoneStore>();

builder.Services.AddPhoneProvisioning(options =>
{
    options.Server = new Uri("wss://pbx.example.internal:8089/ws");   // the PBX's WebSocket address
    options.Domain = "pbx.example.internal";                         // the SIP domain
    // Master keys encrypt the extension passwords. Under Pondhawk One they are mission secrets.
    builder.Configuration.GetSection("Phone:MasterKeys").Bind(options.MasterKeys);
    options.CurrentMasterKey = builder.Configuration["Phone:CurrentMasterKey"];
});

// The PBX's provisioning service, which makes and removes extensions. It is reached with the server's AWS role.
builder.Services.AddPbxProvisioningService(options => builder.Configuration.GetSection("Pbx").Bind(options));

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Serves the login at /phone/ to signed-in users. Use the same path as AddWebPhone.
app.MapPhoneLogin(displayName: user => user.Identity?.Name ?? "Agent");
```

- **Who gets a phone.** `MapPhoneLogin` gives an extension to any signed-in user who asks. Restrict it with the route
  group it returns, for example `.RequireAuthorization("Agents")`.
- **Managing agents.** Inject `AgentPhones` in the app's admin pages: `ProvideAsync(userId, name)` gives an extension
  ahead of time, `RemoveAsync(userId)` takes it away and deletes it from the PBX, `ChangePasswordAsync(userId)` sets a
  new password (the agent's phone signs in again by itself).
- **The store.** `IAgentPhoneStore` is the app's own table, one row per user, with a unique key on the user id. Its
  writes are conditional (`AddAsync` fails when a row exists; `SetNewestSignInAsync` and `ReplacePasswordAsync` compare
  first), so two requests at once can't both win. `samples/Pondhawk.Phone.Demo.Server/Program.cs` has an in-memory one.
- **Settings.** `Pbx` holds the provisioning service's `Address`, `ServerId` and `Region`.
  [docs/provisioning-plan.md](docs/provisioning-plan.md) has the details, and the AWS role the PBX must accept.

### Any other server

Write an `IPhoneLoginSource` and give it to `AddWebPhone`:

```csharp
builder.Services.AddWebPhone("phone/", phone => phone.LoginSource = services =>
    new MyLoginSource(services.GetRequiredService<HttpClient>()));
```

- `GetLoginAsync` returns a `PhoneLogin` (the PBX's address, the extension, its password, the SIP domain, a display
  name and a sign-in id), or `null` when the user has no phone. Get it from the app's server; don't keep it in the
  browser.
- `IsCurrentAsync` says whether that sign-in is still the user's newest. The phone asks before each registration after
  the first. Return `false` when another computer signed in later; throw when the server can't be reached, and the
  phone keeps its calls.
- When the PBX refuses a login, the phone asks for one more. If it gets the same login back, it stops: the PBX blocks
  an address that repeats a refused login.

## Keep call history

The phone tells the app everything that happens; the app keeps what it wants. Write an `IPhoneListener` and register
it. Each listener is given every event, in order:

```csharp
builder.Services.AddSingleton<IPhoneListener, CallHistory>();
```

```csharp
public sealed class CallHistory(HttpClient server) : IPhoneListener
{
    public async Task OnEventAsync(PhoneActivity activity, CancellationToken cancellationToken)
    {
        if (activity is CallEnded ended)
        {
            await server.PostAsJsonAsync("api/calls", new
            {
                ended.Call.RemoteParty.Number,
                ended.Call.Direction,
                ended.Call.Disposition,        // LocalHangUp, RemoteHangUp, Missed, RefusedDoNotDisturb, …
                ended.Call.StartedAt,
                ended.TalkTime,
                RecordingId = ended.Call.Recording.Id,
                ended.Quality?.PacketLossPercent,
            }, cancellationToken);
        }
    }
}
```

**The events.** Each has `At`, the time it happened. Call events carry `Call`, the call as it was then.

| Calls | The phone |
|---|---|
| `CallStarted`, `CallRinging`, `CallAnswered` | `RegistrationChanged` |
| `CallHeld`, `CallResumed` (with `ByOtherParty`) | `DoNotDisturbChanged` |
| `CallMuted`, `CallUnmuted` | `WrapUpStarted`, `WrapUpExtended`, `WrapUpEnded` |
| `CallRecordingStarted`, `…Paused`, `…Resumed`, `…Stopped` | `AudioDevicesChanged` |
| `CallTransferStarted`, `CallTransferred`, `CallTransferFailed`, `CallTransferCancelled` | `PhoneNotice` (a warning or error to show) |
| `CallEnded`: how it ended, `TalkTime`, `Quality` (loss, jitter, round trip) | `ListenerFellBehind` (see below) |

A call refused during do not disturb or wrap-up is told as `CallStarted` then `CallEnded`, with the disposition
`RefusedDoNotDisturb` or `RefusedBusy`. A listener registered late is first told the phone's state as it is now.

**Threads.** A Blazor WebAssembly app has one thread. Anything that blocks it stops the page, the phone included.

- **Await; never block.** No `.Wait()`, `.Result`, `GetAwaiter().GetResult()` or `Thread.Sleep`.
- **The phone never waits for a listener.** Each listener has its own queue, so a slow one delays only itself. Still,
  keep the work small: send the events to the app's server rather than process them in the browser.
- **A listener is not called on a component's renderer.** A component that a listener updates must redraw with
  `InvokeAsync(StateHasChanged)`. The demo's `CallLog.cs` and `Calls.razor` show how.
- **An exception is logged**, and the next event still comes.
- **A listener 10,000 events behind** loses the oldest and is told with `ListenerFellBehind(Dropped)`, before the next
  event.

## Build your own user interface

Use your own user interface when the ready-made phone doesn't fit: built with the app's own components, part of an
agent desk page, or with a layout of your own. The phone's calls, rules and sign-in stay the same; only the user
interface changes.

### How the phone works

```
  your components ── commands ──▶ IPhoneClient ──▶ call rules ──▶ WebRTC (JsSIP) ──▶ PBX
        ▲                              │
        └──── PhoneSnapshot ◀──────────┘   SnapshotChanged: the whole phone, each time it changes
        IPhoneListener ◀── events ─────┘   what happened, in order (history, screen-pops)
```

- **Commands** (`AnswerAsync`, `HoldAsync`, …) return as soon as the phone accepts or refuses them. They don't wait for
  the PBX. A result says only whether the phone took the command.
- **The snapshot** (`PhoneSnapshot`) is the whole phone at one moment: registration, lines, calls, transfers, mute, do
  not disturb, wrap-up, audio devices. Draw the user interface from the newest snapshot only. Never assume a command
  worked; the next snapshot shows what really happened.
- **Events** (`IPhoneListener`) tell what happened. Use them for what a snapshot can't show: "a call was answered",
  "it was held for two minutes".

### 1. Register the phone without the ready-made user interface

Add only `Pondhawk.Phone`:

```sh
dotnet add package Pondhawk.Phone
```

```csharp
using Pondhawk.Phone;
using Pondhawk.Phone.Core;

builder.Services.AddPhone(phone =>
{
    phone.LoginSource = services => new HttpPhoneLoginSource(
        new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) }, "phone/");
    phone.Simulate = false;          // true: a simulated phone, driven by PhoneSimulator, and no login source needed
    phone.Calls = new CoordinatorOptions();
});
```

This registers `IPhoneClient` (the phone), `PhoneSignIn` (gets the login and keeps the phone registered),
`PhoneActivityFeed` (gives events to every `IPhoneListener`) and `PhoneStartup`. All are singletons: the phone lives
as long as the app.

### 2. Start the phone

The ready-made phone starts itself. Yours must start it once, after the app is up, for example from the layout:

```csharp
@inject PhoneStartup Startup

protected override void OnInitialized() => _ = Startup.StartAsync();
```

`StartAsync` starts the event feed, connects the phone and signs in. A second call does nothing and returns the same
task, so it is safe from more than one component. Don't await it during the first render: the sign-in waits for the
app's server.

### 3. Show the phone's state

Read `CurrentSnapshot`, and redraw on `SnapshotChanged`. The event does not come on the renderer, so redraw with
`InvokeAsync`. Unsubscribe when the component goes away.

```razor
@implements IDisposable
@inject IPhoneClient Phone

<p class="status">@Status</p>

@code {
    private PhoneSnapshot? _snapshot;

    protected override void OnInitialized()
    {
        _snapshot = Phone.CurrentSnapshot;
        Phone.SnapshotChanged += OnSnapshotChanged;
    }

    private void OnSnapshotChanged(object? sender, PhoneSnapshot snapshot) =>
        _ = InvokeAsync(() =>
        {
            _snapshot = snapshot;
            StateHasChanged();
        });

    private string Status => _snapshot?.Registrations.FirstOrDefault() switch
    {
        null => "Starting…",
        { State: RegistrationState.Registered or RegistrationState.Refreshing } => _snapshot.Availability switch
        {
            PhoneAvailability.DoNotDisturb => "Do not disturb",
            PhoneAvailability.WrapUp => "Wrap-up",
            _ => "Ready",
        },
        { State: RegistrationState.Failed, Failure.Reason: PhoneFailureReason.InUseElsewhere } => "In use on another computer",
        { State: RegistrationState.Failed } registration => registration.Failure?.Message ?? "Not signed in",
        { State: RegistrationState.Retrying } => "No connection. Trying again…",
        _ => "Signing in…",
    };

    public void Dispose() => Phone.SnapshotChanged -= OnSnapshotChanged;
}
```

**What is in a snapshot**

| Member | What it tells |
|---|---|
| `Registrations[0].State` | `Registering`, `Registered`, `Retrying`, `Failed`, … `Failure` says why it failed. |
| `Availability` | `Available`, `WrapUp` or `DoNotDisturb`: whether a new call rings. |
| `Calls` | Every call the phone has, including one that just ended and is still shown (`IsTerminal`). |
| `Lines` | The two lines: `Idle`, `Ringing`, `Active`, `Held` or `Clearing`, and the call on each. |
| `IsMuted` | Whether the microphone is muted. Mute belongs to the phone, not a call. |
| `WrapUp` | The wrap-up: its call, when it ends (`EndsAt`) and how many calls it refused. |
| `DoNotDisturb`, `MissedWhileDoNotDisturb` | Do not disturb, and the calls it refused. |
| `AttendedTransfers`, `BlindTransfers` | Transfers under way, with their state and destination. |
| `AudioDevices` | The microphone, call speaker and ringtone speaker in use. |

**What is in a call** (`PhoneCallSnapshot`)

| Member | What it tells |
|---|---|
| `Id` | The call's id, for commands. |
| `LineNumber` | 1 or 2. A call to answer is `IncomingRinging` with a line number. |
| `Direction`, `RemoteParty` | Incoming or outgoing; the other person's `Number` and `DisplayName`. |
| `State` | `IncomingRinging`, `OutgoingDialing`, `OutgoingRinging`, `Connecting`, `Connected`, `Disconnected`, `Failed`, … |
| `HoldState` | `None`, `LocalHeld` (the agent held it) or `RemoteHeld` (the other person did). |
| `PendingOperation` | A command under way (`Answering`, `Holding`, `Transferring`, …). Disable the buttons it would clash with. |
| `OwnsLocalAudio`, `IsAudible` | Whether this call has the microphone and speaker, and whether audio flows. |
| `StartedAt`, `ConnectedAt`, `EndedAt` | For timers. |
| `Disposition`, `Failure` | How it ended, and why when it failed. |
| `Recording` | `State` (`Unavailable`, `Ready`, `Recording`, `Paused`, `Unknown`), and `Id` to keep with the app's record. |

### 4. Send commands

Every command returns a `CommandResult`. When `IsAccepted` is false, `Failure.Message` says why, in words for the
agent. Commands can also throw when the phone has gone away; show a message rather than let the page fail.

```razor
@foreach (var call in Calls)
{
    <div class="call">
        <strong>@(call.RemoteParty.DisplayName ?? call.RemoteParty.Number)</strong> @call.State

        @if (call.State == CallState.IncomingRinging)
        {
            <button @onclick="() => RunAsync(() => Phone.AnswerAsync(call.Id))">Answer</button>
            <button @onclick="() => RunAsync(() => Phone.RejectAsync(call.Id))">Decline</button>
        }
        else if (!call.IsTerminal)
        {
            <button disabled="@(call.PendingOperation != CallOperation.None)"
                    @onclick="() => RunAsync(() => call.HoldState == HoldState.LocalHeld
                        ? Phone.SwitchToAsync(call.Id) : Phone.HoldAsync(call.Id))">
                @(call.HoldState == HoldState.LocalHeld ? "Resume" : "Hold")
            </button>
            <button @onclick="() => RunAsync(() => Phone.HangUpAsync(call.Id))">Hang up</button>
        }
    </div>
}

<input @bind="_number" placeholder="Number" />
<button @onclick="() => RunAsync(async () => await Phone.MakeCallAsync(
            new DialRequest(_number, AccountId.Primary)))">Call</button>
<button @onclick="() => RunAsync(() => Phone.SetMutedAsync(!(_snapshot?.IsMuted ?? false)))">
    @(_snapshot?.IsMuted == true ? "Unmute" : "Mute")
</button>

@if (_error is not null)
{
    <p role="alert">@_error</p>
}

@code {
    private string _number = "";
    private string? _error;

    // Calls on a line, in line order. A call that just ended stays a moment, with how it ended.
    private IEnumerable<PhoneCallSnapshot> Calls =>
        _snapshot?.Calls.Where(c => c.LineNumber is not null).OrderBy(c => c.LineNumber)
        ?? Enumerable.Empty<PhoneCallSnapshot>();

    private async Task RunAsync(Func<Task<CommandResult>> command)
    {
        _error = null;
        try
        {
            var result = await command();
            if (!result.IsAccepted)
            {
                _error = result.Failure?.Message ?? "The phone refused.";
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _error = "The phone did not respond. Try again, or reload the page.";
        }
    }
}
```

**All the commands** (on `IPhoneClient`)

| Area | Commands |
|---|---|
| Calls | `MakeCallAsync(new DialRequest(number, AccountId.Primary))` (returns the new call's id), `AnswerAsync`, `RejectAsync`, `HangUpAsync` |
| Two lines | `HoldAsync`, `ResumeAsync`, `SwitchToAsync` (makes a call the active one, holding the other) |
| Audio | `SetMutedAsync`, `GetAudioDevicesAsync`, `SelectAudioDevicesAsync(new AudioDeviceSelection(mic, speaker, ringtone))`, `ReadAudioLevelsAsync` (for a level meter) |
| Keypad | `SendDtmfAsync(callId, DtmfDigit.D5)` |
| Transfer | `BlindTransferAsync(callId, "101")`; attended: `BeginAttendedTransferAsync` (returns a transfer id), then `CompleteAttendedTransferAsync` or `CancelAttendedTransferAsync` |
| Call center | `SetDoNotDisturbAsync`, `EndWrapUpAsync`, `ExtendWrapUpAsync`, `SetRecordingAsync(callId, true)` |

Rules the phone keeps for you, so your buttons need not:

- **Answering during a call** holds the call in progress first. So does `MakeCallAsync`.
- **Two lines at most.** By default a third incoming call is refused (`RefusedBusy`); `Calls.Lines` sets what happens.
- **Do not disturb and wrap-up** refuse incoming calls; calling out still works.
- **Recording** is on the PBX. `Recording.State` says what the PBX really does; `Unknown` means it didn't answer.

### 5. What the ready-made phone does that yours must do

The phone itself makes the call's audio. The ready-made user interface adds the rest; a custom one must do these
itself, in a small JavaScript module of its own.

1. **Play the ringtone** (rule D-6: the user interface plays it, on the device the agent chose). Ring while a call is
   `IncomingRinging` with a line and no `PendingOperation`, on `AudioDevices.RingDevice`. While another call has the
   audio (`OwnsLocalAudio`), play a short call-waiting tone on `AudioDevices.OutputDevice` instead: a full ring on room
   speakers goes into the microphone. While a call is `OutgoingRinging` and no call has the audio, play a ringback
   tone. Stop when the snapshot no longer asks for a sound.
   Use one `<audio>` element and `setSinkId(deviceId)` to choose the speaker.
2. **Get the sound allowed.** Browsers play nothing until the agent has clicked or typed on the page. If `play()` fails
   with `NotAllowedError`, tell the agent to click anywhere, and start the sound on the first `pointerdown` or
   `keydown`.
3. **Warn before the page closes during a call.** Closing or reloading the page ends the call. Add a
   `beforeunload` handler that calls `preventDefault()` while there is a call.
4. **Remember the chosen devices.** The phone forgets them when the page reloads. Save the selection (for example in
   `localStorage`) and call `SelectAudioDevicesAsync` again after registration. A saved device that is gone falls back
   to the default, and the phone says so with a `PhoneNotice`.
5. **Show notices.** Register an `IPhoneListener` and show each `PhoneNotice` (for example "the chosen speaker is gone").
6. **Offer the sign-in again.** After "In use on another computer" or a refused login, offer a button that calls
   `PhoneSignIn.StartAsync()` (inject `PhoneSignIn`). `PhoneSignIn.State` is `AppUnreachable` when the app's server
   can't be reached, and `NoPhone` when the user has no extension.
7. **Optional:** a notification while the tab is hidden, keys, and a level meter (`ReadAudioLevelsAsync`, opened only
   while the meter is shown).

`src/Pondhawk.Phone.Blazor` is the reference for all of it: `SoftPhone.razor.cs` (`SoundFor`, `UpdateSoundAsync`),
`PhoneText.cs` (the messages) and `wwwroot/phone.js` (sounds, devices, the page-close warning, notifications, keys).

### 6. Test it

- Develop and test against the simulated phone (`phone.Simulate = true` and `PhoneSimulator`).
- In bUnit tests, register the phone with `AddPhone(phone => phone.Simulate = true)` and drive calls with
  `PhoneSimulator`. Wait for the result (`WaitForAssertion`), because the phone answers in the background.
- `samples/Pondhawk.Phone.Demo/check.mjs` shows how to drive a published app in headless Chrome.

## Build and publish this repository

Needs the .NET 10 SDK and Node (to bundle the JavaScript).

```sh
dotnet test --solution Pondhawk.WebPhone.slnx
cd src/Pondhawk.Phone/WebRtc/js && npm test
```

`samples/Pondhawk.Phone.PbxCheck` and the demo's `check.mjs` use the phone in headless Chrome. They call the PBX, so
they need the VPN and the extension's password, and they do not run on GitHub.

**The public API.** Each package lists what apps may use in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. A
change to it fails the build until the files record it, so that no change to the public API goes unseen. A new member
goes in `PublicAPI.Unshipped.txt`; at a release, its lines move to `PublicAPI.Shipped.txt`.

**Publish**

1. Run `scripts/pack.sh 0.3.0 artifacts/packages` to pack, and to build the demo from the packages alone.
2. Move the lines of each `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt`, and commit.
3. Push the commit to `main`, then a version tag such as `v0.3.0` on it. GitHub tests, packs and publishes to
   nuget.org, and mirrors the packages to GitHub Packages (`.github/workflows/publish.yml`).

A version on nuget.org is permanent: it can be unlisted, never replaced or deleted. Publishing uses nuget.org Trusted
Publishing (a policy for this repository, `publish.yml` and the `nuget.org` environment), so there is no API key.
