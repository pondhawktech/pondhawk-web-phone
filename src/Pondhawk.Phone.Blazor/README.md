# Pondhawk.Phone.Blazor

A ready-made softphone for Blazor WebAssembly apps: calls in the browser over WebRTC, through a FreePBX or Asterisk
PBX. It floats in a corner of the app and keeps its calls while the pages change. Two lines, hold, mute, keypad, blind
and attended transfer, device selection, ringtone, click-to-call, do not disturb, wrap-up and call recording. It follows
the app's Telerik theme when there is one.

```csharp
// Program.cs. "phone/" is where the app's server serves the signed-in user's phone login.
builder.Services.AddWebPhone("phone/");
```

```razor
@* The main layout, outside @Body *@
<SoftPhone Shortcuts="PhoneShortcuts.Default" NotifyCalls="true"
           OnCallAnswered="@(call => Navigation.NavigateTo($"customers/by-phone/{call.RemoteParty.Number}"))" />

@* Any page *@
<PhoneLink Number="@customer.Phone" />
```

- `OnCallAnswered` opens the caller's record (screen-pop).
- `Shortcuts` gives keys for answer, hang up, mute and hold. `NotifyCalls` shows a notification for a call while the
  tab is hidden.
- `phone.Simulate = true` gives a simulated phone for building without a PBX.
- Register an `IPhoneListener` to keep call history.

The app's ASP.NET Core server gives each agent an extension and serves the login with
[Pondhawk.Phone.Provisioning](https://www.nuget.org/packages/Pondhawk.Phone.Provisioning).

Documentation: [add the phone to a Blazor app](https://github.com/pondhawktech/pondhawk-web-phone#add-the-phone-to-a-blazor-app)
