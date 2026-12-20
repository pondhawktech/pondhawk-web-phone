# Pondhawk Web Phone

A softphone for any Blazor app: calls over WebRTC to the Pondhawk PBX, with the calls and the user interface in
separate packages. Two lines, hold, mute, keypad, both kinds of transfer, device selection and click-to-call.

| Package | What it is |
|---|---|
| `Pondhawk.Phone` | The API, the call rules and a simulator. Comes with the other two. |
| `Pondhawk.Phone.WebRtc` | Calls through the PBX |
| `Pondhawk.Phone.Blazor` | The user interface |

- **Add it to an app, or try the demo:** [samples/Pondhawk.Phone.Demo](samples/Pondhawk.Phone.Demo/README.md)
- **Decisions, rules, and what we learned about browsers and the PBX:** [docs/design.md](docs/design.md)

## Build

Needs the .NET 10 SDK and Node (to bundle the JavaScript).

    dotnet test Pondhawk.WebPhone.slnx
    cd src/Pondhawk.Phone.WebRtc/js && npm test

`samples/Pondhawk.Phone.PbxCheck` and the demo's `check.mjs` use the phone in headless Chrome. They call the PBX, so
they need the VPN and the extension's password, and they do not run on GitHub.

## Publish

1. Run `scripts/pack.sh 0.1.0 artifacts/packages` to pack, and to build the demo from the packages alone.
2. Push a version tag such as `v0.1.0`. GitHub tests, packs and publishes to the private feed.
