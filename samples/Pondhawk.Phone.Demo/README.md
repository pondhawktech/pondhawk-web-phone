# Phone demo

The web phone in an ordinary Blazor WebAssembly app: click-to-call on the contacts page, a caller page that opens when
somebody calls, and calls that go on while the pages change.

    dotnet run                                          # simulated far end, no PBX
    dotnet publish -c Release && node serve.mjs         # real calls, http://localhost:5198
    dotnet publish -c Release && node check.mjs         # every check, headless Chrome, about 2 minutes

Real calls need the VPN, and the extension's password in `~/.config/pondhawk-web-phone/password` (mode 600).
Only one phone can use the extension at a time: a second one silently takes over its calls.

To play recordings of real calls, set `RECORDING_BUCKET` and `AWS_PROFILE` before `serve.mjs` or `check.mjs`. The app keeps each
recording's id with the caller (`Recordings.cs`), and the caller's page shows a player when the file is there.

`node check.mjs agents` tests two agents and the queue. It also needs the password of extension `111`, in `password-111` in the
same folder.

## Adding the phone to an app

Add the private feed `https://nuget.pkg.github.com/pondhawktech/index.json` (it needs a GitHub token that can read
packages), then one package. It brings `Pondhawk.Phone`, which makes the calls:

    dotnet add package Pondhawk.Phone.Blazor

```csharp
builder.Services.AddWebPhone("phone/");
```

That is the whole phone. `phone/` is where the app's server maps the phone's login (`MapPhoneLogin`), beside the app; the
phone asks it for the signed-in user's extension and password. Its options set the call rules, another login source, or a
simulated phone for building an app without a PBX (`phone.Simulate = true`, driven by the `PhoneSimulator` service):

```csharp
builder.Services.AddWebPhone("phone/", phone =>
    phone.Calls = new CoordinatorOptions { Recording = new RecordingPolicy { Enabled = true } });
```

An app whose server is not ASP.NET Core with `Pondhawk.Phone.Provisioning` sets `phone.LoginSource` to an
`IPhoneLoginSource` it writes (the demo's is `DemoLogin` in `Program.cs`):

- `GetLoginAsync` returns the PBX's address, the extension, its password and a sign-in id, or null when the user has no
  phone. Ask the app's server for it; don't keep it in the browser.
- `IsCurrentAsync` says whether that sign-in is still the user's newest. The phone asks before each registration after the
  first, and stops with "In use on another computer" when it isn't, so that two computers don't take turns with the calls.
  Throw when the server can't be reached: the phone then keeps its calls.
- When the PBX refuses the login, the phone asks for it once more. A different login is tried; the same one is not, because
  the PBX blocks an address that repeats a refused login.

See [docs/provisioning-plan.md](../../docs/provisioning-plan.md) for how the app's server makes the logins. The app's
server adds `Pondhawk.Phone.Provisioning` (`AddPhoneProvisioning`, `AddPbxProvisioningService`, `MapPhoneLogin`).
`samples/Pondhawk.Phone.Demo.Server` does all of it; its `check.mjs` runs the live tests on the PBX's test range.

Then, in the layout and outside the page body:

```razor
<SoftPhone OnCallAnswered="@(call => Navigation.NavigateTo($"caller/{call.RemoteParty.Number}"))" />
```

The phone starts with it. `OnCallAnswered` opens the caller's page when the agent answers. `OnIncomingCall` is raised when
a call starts to ring, also during another call: navigating then would take the agent away from the page of the call they
are on. The phone says when the user has no extension or the app cannot be reached, and offers "Use the phone here" after
another computer took over, and "Try again" after a refusal.

- **Keys:** `<SoftPhone Shortcuts="PhoneShortcuts.Default" />` answers with Alt+Shift+A, hangs up with Alt+Shift+X, mutes
  with Alt+Shift+M and holds or resumes with Alt+Shift+H, from anywhere in the app. Or give your own `PhoneShortcuts`.
- **Notifications:** `<SoftPhone NotifyCalls="true" />` shows a notification when a call rings while the app's tab is
  hidden. The browser asks the agent once, the first time they click in the phone.

### Call history

The phone keeps no history. It tells the app everything that happens, and the app keeps what it wants. Register an
`IPhoneListener`; the demo's is `CallLog.cs`, shown on its Calls page:

```csharp
builder.Services.AddSingleton<IPhoneListener, MyCallHistory>();
```

It is given each event in order: a call started, rang, was answered, held, resumed, muted, recorded, transferred and
ended (with how, the talk time and the call's audio quality), and the phone's own: registration, do not disturb and
wrap-up. Calls refused during do not disturb or wrap-up are told too. In the browser everything runs on one thread:

- The phone never waits for a listener. Each has its own queue; a slow one delays only itself.
- Await, never block (`.Wait()`, `.Result`), and send the events to the app's server rather than do heavy work here.
- A listener is not called on a component's renderer. A component it updates redraws with `InvokeAsync`.
- An exception is logged, and the next event still comes. A listener 10,000 events behind loses the oldest and is told.

- On any page: `<PhoneLink Number="(813) 555-0100" />`, or `await PhoneUi.CallAsync(number)` from code.
- **Colors, corners, font and text size follow the app's Telerik theme**, light or dark, with nothing to set up. Without
  Telerik the phone uses its own colors and the app's font, and dark mode follows the app's `color-scheme`.
- To change any of it, set the `--phone-*` variables at the top of `phone.css`.
- The phone floats above Telerik's windows, so a call can be answered while one is open (`--phone-z-index`).
- `<SoftPhone Floating="false" />` puts the phone in the page instead of the corner.
- Wrap-up is on, at 60 seconds. Recording is off. To change them, set `phone.Calls`, as `Program.cs` does. See [docs/call-center-plan.md](../../docs/call-center-plan.md).
