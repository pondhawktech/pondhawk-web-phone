# Pondhawk.Phone

The calls of the Pondhawk web phone: a softphone for Blazor WebAssembly apps that makes and takes calls in the
browser over WebRTC, through a FreePBX or Asterisk PBX. It has two lines, hold, mute, a keypad, blind and attended
transfer, audio device selection, do not disturb, wrap-up and call recording, and a simulator for building without a PBX.

Most apps add [Pondhawk.Phone.Blazor](https://www.nuget.org/packages/Pondhawk.Phone.Blazor), the ready-made user
interface, which brings this package. Add this one alone to build your own user interface:

```csharp
builder.Services.AddPhone(phone =>
    phone.LoginSource = services => new HttpPhoneLoginSource(
        new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) }, "phone/"));
```

Then start it with `PhoneStartup.StartAsync()`, draw from `IPhoneClient.CurrentSnapshot` and `SnapshotChanged`,
and send commands such as `AnswerAsync`, `HoldAsync` and `MakeCallAsync`.

- **Call history:** register an `IPhoneListener`. It is given every phone and call event, in order: started, answered,
  held, transferred, ended with its talk time and audio quality. The phone keeps no history itself.
- **Simulation:** `phone.Simulate = true`, with calls driven by the `PhoneSimulator` service.

Documentation: [build your own user interface](https://github.com/pondhawktech/pondhawk-web-phone#build-your-own-user-interface) ·
[call history](https://github.com/pondhawktech/pondhawk-web-phone#keep-call-history) · [the phone's login](https://github.com/pondhawktech/pondhawk-web-phone#give-the-phone-its-login)
