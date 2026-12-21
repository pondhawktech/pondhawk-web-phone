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
builder.Services.AddPhoneUi();
builder.Services.AddSingleton<IPhoneClient>(services => new InProcessPhoneClient(new WebRtcPhoneProvider(
    services.GetRequiredService<IJSRuntime>(), new WebRtcPhoneOptions())));
```

After the app is built, connect, and sign the phone in with the login your app's server gives for the signed-in user:

```csharp
await phone.ConnectAsync();
await new PhoneSignIn(phone, loginSource).StartAsync();
```

`loginSource` is an `IPhoneLoginSource` the app writes (the demo's is `DemoLogin` in `Program.cs`):

- `GetLoginAsync` returns the PBX's address, the extension, its password and a sign-in id, or null when the user has no
  phone. Ask the app's server for it; don't keep it in the browser.
- `IsCurrentAsync` says whether that sign-in is still the user's newest. The phone asks before each registration after the
  first, and stops with "In use on another computer" when it isn't, so that two computers don't take turns with the calls.
  Throw when the server can't be reached: the phone then keeps its calls.
- When the PBX refuses the login, the phone asks for it once more. A different login is tried; the same one is not, because
  the PBX blocks an address that repeats a refused login.

See [docs/provisioning-plan.md](../../docs/provisioning-plan.md) for how the app's server makes the logins. The app's
server adds `Pondhawk.Phone.Provisioning` (`AddPhoneProvisioning`, `AddPbxProvisioningService`, `MapPhoneLogin`), and the
browser uses `HttpPhoneLoginSource`. `samples/Pondhawk.Phone.Demo.Server` does all of it; its `check.mjs` runs the live
tests on the PBX's test range.

Then, in the layout and outside the page body:

```razor
<SoftPhone OnCallAnswered="call => Navigation.NavigateTo($"caller/{call.RemoteParty.Number}")" />
```

`OnCallAnswered` opens the caller's page when the agent answers. `OnIncomingCall` is raised when a call starts to ring,
also during another call: navigating then would take the agent away from the page of the call they are on.

Register the app's `PhoneSignIn` as a service (`AddSingleton`), and start it once the phone is connected. The phone then
says when the user has no extension or the app cannot be reached, and offers "Use the phone here" after another computer
took over, and "Try again" after a refusal.

- On any page: `<PhoneLink Number="(813) 555-0100" />`, or `await PhoneUi.CallAsync(number)` from code.
- **Colors, corners, font and text size follow the app's Telerik theme**, light or dark, with nothing to set up. Without
  Telerik the phone uses its own colors and the app's font, and dark mode follows the app's `color-scheme`.
- To change any of it, set the `--phone-*` variables at the top of `phone.css`.
- The phone floats above Telerik's windows, so a call can be answered while one is open (`--phone-z-index`).
- `<SoftPhone Floating="false" />` puts the phone in the page instead of the corner.
- Wrap-up is on, at 60 seconds. Recording is off. To change them, give `InProcessPhoneClient` its options, as `Program.cs`
  does. See [docs/call-center-plan.md](../../docs/call-center-plan.md).
