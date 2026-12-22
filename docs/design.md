# Design

A WebRTC softphone that any Blazor app can host, connected to the Pondhawk PBX (FreePBX 17, Asterisk 22,
repository `pondhawk-pbx`). It was started in `pondhawk-telephony`, a desktop phone, and moved here on 2026-12-20
without the desktop parts. The earlier history, specification and decision records are there.

## Decisions

Made with the owner 2026-12-19, and W-11 and W-12 on 2026-12-20.

| # | Decision |
|---|---|
| W-1 | **VPN only.** The browser reaches the PBX over WireGuard. No new public ports, no STUN or TURN. |
| W-2 | **Plain Blazor UI**, themed with CSS variables. No Telerik dependency, so no host app needs a license. |
| W-3 | The web phone gets **its own extension**. Dialling `100` from the business menu still rings Linphone only, until the pilot passes. |
| W-4 | The pilot is a **standalone demo app** in this repository. |
| W-5 | First release: call, answer, reject, hang up, mute, hold, keypad, device selection, **two lines, blind and attended transfer, click-to-call and screen-pop**. The voicemail indicator is out. |
| W-6 | **One user, one extension.** The login comes from local configuration and never enters the repository. |
| W-7 | Packages go to **GitHub Packages** (private). Changed 2026-12-22: the repository is public, and packages go to **nuget.org** (MIT), mirrored to GitHub Packages. |
| W-8 | **JsSIP**, not SIP.js. JsSIP released 3.15.1 on 2026-12-17; SIP.js last published to npm in October 2022. |
| W-9 | **Blazor WebAssembly first.** On Blazor Server a lost circuit would also lose call control. |
| W-10 | **G.711 first**, matching the Telnyx trunk, so Asterisk does not transcode. |
| W-11 | **Its own repository and three packages**, versioned together: the calls, the user interface, and (since 2026-12-21, P-6) the app server's side of provisioning. No second way to make calls is expected; `IPhoneProvider` would allow one. |
| W-12 | 933 (the 911 test number) from the web extension is not needed in the pilot. |

## Packages

| Package | Contents | May reference |
|---|---|---|
| `Pondhawk.Phone` | Calls in the browser through JsSIP, with the JavaScript bundled (`WebRtc`), the API, call rules (`Core`), what a provider must do (`Providers`), the client that runs in the app (`InProcess`), `Simulation`, and `Hosting`, which puts them together (`AddPhone`). Apps see only the API, the call rules' options and `Hosting`; the rest is internal. | nothing of ours |
| `Pondhawk.Phone.Blazor` | Dial pad, calls, transfers, devices, ringtone, click-to-call. | `Pondhawk.Phone` |

`DependencyRuleTests` enforces this, and the layers inside `Pondhawk.Phone`.

## Rules

The code refers to these by number.

| # | Rule |
|---|---|
| D-1 | **Hold is a flag beside the call's state**, not a state. Either side can hold, and both can at once. |
| D-2 | **The provider registers again after a failure**, not the call rules. Two layers retrying would double the rate. |
| D-3 | **Logging goes through `Pondhawk.Logging`**, and measurements through .NET's own meters. No exporter is chosen here. |
| D-4 | **The phone keeps no database.** Call history belongs to the app, which builds it with an `IPhoneListener`. |
| D-5 | **Audio levels have their own stream**, outside the events. A lost sample is only a frame a meter did not draw. |
| D-6 | **The user interface plays the ringtone**, on the device the user chose. The provider does not. |
| D-7 | **The PBX records, and the phone shows only what the PBX says.** The phone never assumes that a request worked. |

## Found while calling the PBX from a bare page

The PBX side is ready: extension `110` at `wss://pbx-vpn.pondhawktech.com:8089/ws` (`pondhawk-pbx` D-29, issue #6).
The bare page stayed in `pondhawk-telephony` (`spikes/web-call`).

- Passed 2026-12-19 over the VPN, with JsSIP 3.15.1 and Chrome 159: registration, an outbound call, audio both ways
  (G.711 mu-law, no packets lost in 4 s, 29 ms round trip), mute, hold, resume, and an RFC 4733 keypad tone.
- No STUN or TURN was needed. JsSIP's default keypad method is SIP INFO, so ask for `RFC2833`.
- A refused login must not be retried: the PBX's fail2ban blocks the address.
- Two outside calls through Telnyx with a real microphone carried audio both ways, with no packets lost.
- **A call has no audio in either direction if Chrome hides the computer's address.** Until the page may use the
  microphone, Chrome offers only a random `.local` name and `c=IN IP4 0.0.0.0`. Asterisk can't send to that: the call
  is answered, but encryption never completes. Reproduced against `*43`. The first outside call, made as the microphone
  was being allowed, failed with matching signs (PBX log: "placed on hold", "Error sending STUN request"). Later calls worked.
  **So:** get the microphone when the phone registers, not when a call starts, and never send an offer or answer
  that has only `.local` addresses. Report an error instead of making a silent call.
- An incoming call, placed by the PBX, rang, was answered and carried audio both ways. The owner confirmed it 2026-12-19.

## Found while building the calls

`samples/Pondhawk.Phone.PbxCheck` runs the published, trimmed phone in headless Chrome against the PBX
(`dotnet publish -c Release && node check.mjs`, about 90 s). Every call stays inside the PBX: for transfers, extension
`110` calls itself. Passed 2026-12-19: two lines, changing microphone and speaker in mid-call, blind and attended transfer,
a refused microphone, a second phone in the same browser, and a call that survives a closed and a dead connection.

- **Core gap, fixed:** dialling a second call did not hold the first. In a browser both calls share the microphone, so the
  first caller would have heard the second conversation. Dialling now holds first, as answering already did.
- **A dead VPN does not close the connection.** The phone registers again each minute to check. With no reply, it connects
  again after about 32 s more. The check runs every 5 s in the spike and noticed after 34 s.
- **After connecting again, each live call is announced to the PBX again** (a re-INVITE). Without that, the PBX reports a
  hang-up to the old connection and the call stays on the screen.
- The microphone is opened at registration to get permission, then closed, and opened again for each call. So the browser
  shows it in use only during calls.
- JsSIP ends a call if the PBX refuses to hold or resume it. The phone reports that call as failed.
- A hook-flash is refused: browsers cannot send one.

## Found while building the user interface

`samples/Pondhawk.Phone.Demo` is the demo app. `node check.mjs` there uses it with real clicks in headless Chrome, on the
simulator and on the PBX (echo test, and extension `110` calling itself). Its README shows how to add the phone to an app.
Passed 2026-12-19.

- **Queues lost messages, fixed.** Three used `BoundedChannelFullMode.DropWrite`, where `TryWrite` reports success for an
  item it threw away. Now commands are refused, the runtime's own messages wait, and slow readers get a new snapshot.
- **Core gaps, fixed:** a confirmed hold or resume was still reported as pending, which kept buttons disabled; two dialled
  calls that were both answered shared the microphone (the later one is now held); tones and mute changes could change places.
- **Browsers play no sound until the user clicks or types once on the page.** After a reload the phone can't ring until
  then. It says so, and the first click starts the ringtone if a call is waiting.
- The phone makes its own sounds: ringtone, a quiet tone for a second call, and the ringing heard while calling out.
- A hold requested while another hold of the same call is under way now joins it. A browser refuses the second one.
- **One extension, one phone.** Another page registered as `110` takes its calls until this phone's next check, up to a
  minute later, and both show "Ready". Seen in testing with the old bare page open. Close that page.
- A hidden tab still rings at once (about 0.5 s) with Chrome's timers slowed to one a second.
- The PBX takes 10 digits, or 1 and 10 digits, without `+`. Click-to-call removes punctuation and the `+` of `+1`.
- A reload or closed tab ends the call, so the browser asks first during a call.

## In an app that uses Telerik

The phone reads the theme's `--kendo-*` variables when they exist, so it follows the theme without a Telerik reference.
Checked 2026-12-20 with Telerik UI for Blazor 16.1 in headless Chrome, themes Meridian (light and dark), Default and
Bootstrap: an incoming call over an open modal window is visible and can be answered.

- Telerik's style sheet puts windows at layer 11500 and popups at 12000. The phone is at 11900.
- White on the Default theme's green has a contrast of only 2.7. That is Telerik's own pair; its Success button is the same.
- The device lists are the browser's own, so they look plainer than Telerik's.

## Pilot

Passed 2026-12-20, by the owner with a headset:

- Echo test and ringtone, on the right devices.
- An outside call, with an attended transfer.
- A call from the PBX, with the demo tab in the background for one minute.

The open page was also still registered, and took calls, after 10 hours. An internal call to `110` now stops ringing after
60 seconds (pondhawk-pbx issue 8).

## To check

- Chrome slows timers further, to one a minute, after a tab is hidden for 5 minutes. Not tested: the pilot's
  background call came after one minute.
- Chrome may ask for permission when a page connects to a private VPN address .
- A host app must allow the PBX in its Content-Security-Policy (`connect-src`) and allow the microphone.
- The browser can read the extension's password. Each later user needs their own extension.
- Public access would need its own security review, and probably TURN. It is not planned (W-1).
