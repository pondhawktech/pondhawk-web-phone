# Pondhawk Web Phone

A softphone for any Blazor app: calls over WebRTC to the Pondhawk PBX, with the calls and the user interface in
separate packages. Two lines, hold, mute, keypad, both kinds of transfer, device selection, click-to-call, do not disturb,
wrap-up and call recording.

| Package | What it is |
|---|---|
| `Pondhawk.Phone` | Calls over WebRTC, the call rules, the API, the call history events and a simulator |
| `Pondhawk.Phone.Blazor` | The user interface. Brings the other one. |
| `Pondhawk.Phone.Provisioning` | For the app's ASP.NET Core server: gives agents extensions and serves the phone's login |

- **Add it to an app, or try the demo:** [samples/Pondhawk.Phone.Demo](samples/Pondhawk.Phone.Demo/README.md)
- **Wrap-up and call recording:** [docs/call-center-plan.md](docs/call-center-plan.md)
- **Giving each agent an extension, and the phone its login:** [docs/provisioning-plan.md](docs/provisioning-plan.md)
- **Decisions, rules, and what we learned about browsers and the PBX:** [docs/design.md](docs/design.md)

## Build

Needs the .NET 10 SDK and Node (to bundle the JavaScript).

    dotnet test --solution Pondhawk.WebPhone.slnx
    cd src/Pondhawk.Phone/WebRtc/js && npm test

`samples/Pondhawk.Phone.PbxCheck` and the demo's `check.mjs` use the phone in headless Chrome. They call the PBX, so
they need the VPN and the extension's password, and they do not run on GitHub.

Each package lists what apps may use in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. A change to it fails the
build until the files record it, so that no change to the public API goes unseen. A new member goes in
`PublicAPI.Unshipped.txt`; at a release, its lines move to `PublicAPI.Shipped.txt`.

## Publish

1. Run `scripts/pack.sh 0.1.0 artifacts/packages` to pack, and to build the demo from the packages alone.
2. Push a version tag such as `v0.1.0`. GitHub tests, packs and publishes to the private feed.
