# Phone demo

The web phone in an ordinary Blazor WebAssembly app: click-to-call on the contacts page, a caller page that opens when
somebody calls, and calls that go on while the pages change.

    dotnet run                                          # simulated far end, no PBX
    dotnet publish -c Release && node serve.mjs         # real calls, http://localhost:5198
    dotnet publish -c Release && node check.mjs         # every check, headless Chrome, about 2 minutes

Real calls need the VPN, and the extension's password in `~/.config/pondhawk-web-phone/password` (mode 600).
Only one phone can use the extension at a time: a second one silently takes over its calls.

## Adding the phone to an app

Add the private feed `https://nuget.pkg.github.com/pondhawktech/index.json` (it needs a GitHub token that can read
packages), then two packages:

    dotnet add package Pondhawk.Phone.Blazor   # the phone's UI
    dotnet add package Pondhawk.Phone.WebRtc   # calls through the PBX

```csharp
builder.Services.AddPhoneUi();
builder.Services.AddSingleton<IPhoneClient>(services => new InProcessPhoneClient(new WebRtcPhoneProvider(
    services.GetRequiredService<IJSRuntime>(), new WebRtcPhoneOptions { Server = new Uri("wss://…/ws") })));
```

After the app is built, connect and register (see `StartPhoneAsync` in `Program.cs`). Then, in the layout and outside the page body:

```razor
<SoftPhone OnIncomingCall="call => Navigation.NavigateTo($"caller/{call.RemoteParty.Number}")" />
```

- On any page: `<PhoneLink Number="(813) 555-0100" />`, or `await PhoneUi.CallAsync(number)` from code.
- Colors and sizes: set the `--phone-*` variables at the top of `phone.css`. Dark mode follows the app's `color-scheme`.
- `<SoftPhone Floating="false" />` puts the phone in the page instead of the corner.
