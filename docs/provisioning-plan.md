# Plan: automatic provisioning

Status: **decided with the owner 2026-12-21; steps 1 to 4 done 2026-12-21.** P-14 done 2026-12-21. Published as 0.2.0 on 2026-12-21 (P-16). The review fixes of 2026-12-21 (conditional store writes, claiming after registration) change the store and the login source: published as 0.3.0 on 2026-12-21. Each agent gets a web phone extension without anyone typing a
login, and loses it when they stop being an agent. The host app controls all of it.

## Decisions

| # | Decision |
|---|---|
| P-1 | **The app's server creates the extension** when a user becomes an agent. No one creates extensions in FreePBX by hand. |
| P-2 | **The password is kept in the app's database, encrypted**, next to the user. The app's server makes it up. |
| P-3 | **The PBX's WebSocket address comes with the login**, so one app can serve customers with different PBXs. |
| P-4 | **When a user stops being an agent, the extension is deleted** at once. Recordings stay: they belong to the app's records. |
| P-5 | **Each app has a range of extension numbers** on its PBX, such as 200–299, and takes the next free one. |
| P-6 | **A third package, `Pondhawk.Phone.Provisioning`**, for the app's .NET server. This changes the "two packages" decision. |
| P-7 | **App servers run in AWS** and reach the PBX privately (same VPC, or peered). |
| P-8 | **Queue membership is not provisioned** for now. It stays in FreePBX, as decided for queues before. |
| P-9 | **Last sign-in wins.** An agent signed in at a second computer takes the calls; the first phone stops and says so. |
| P-10 | **Tested on the PBX in a test range**, such as 900–919, with a test caller. Extensions 110 and 111 stay as they are. |
| P-11 | **A small Pondhawk service on the PBX** creates and deletes web phone extensions, and nothing else. FreePBX's API stays off. |
| P-12 | **The app's server proves who it is with its AWS IAM role.** No shared secret to store or rotate. |
| P-13 | **A phone asks the app's server whether it is still the current one** before it registers again. |
| P-14 | **Passwords are encrypted under a master key held as a mission secret** (`Phone:MasterKeys:<id>`, `Phone:CurrentMasterKey`), as pondhawk-identity's `SecretProtector`; not Data Protection's key store. Decided 2026-12-21. |
| P-15 | **The app's live range is 300–399.** Decided 2026-12-21. |
| P-16 | **0.2.0 of all three packages is published once P-14 is built and tested**, after the owner's yes. |

Why not FreePBX's API (P-11): the PBX turns it off on purpose (`harden.sh` in pondhawk-pbx), it opens all of FreePBX's
administration, and its "add extension" ignores settings a web phone needs (WebRTC, DTLS, one contact); the PBX's
`configure-web.sh` has to write those into FreePBX's database itself.

Why the app's server for P-9: the PBX lets a new registration replace the old one, but the old phone registers again
within a minute and takes the extension back, so the two would keep swapping.

## How it works

1. **A user becomes an agent.** The app's server asks the PBX service for the next free extension in its range, with a
   password it made up and the user's name. It saves the number and the encrypted password with the user.
2. **The agent signs in to the app.** The browser asks the app's server for its phone login: address, extension, domain,
   password, and a sign-in id. Only the signed-in user can get their own login, over HTTPS. The browser keeps none of it.
3. **The phone registers.** Before each registration after the first, it asks the app's server whether its sign-in id is
   still the newest. If not, it unregisters and shows "In use on another computer".
4. **The PBX refuses the login.** The phone asks the app's server for the login once more, in case it changed. Refused
   again, it stops: trying again would make the PBX's fail2ban block the office's address.
5. **The user stops being an agent.** The app's server asks the PBX service to delete the extension, then deletes the
   password. The phone, if open, is refused at its next registration and stops.

A password the browser receives can be read by the signed-in user: Asterisk accepts only fixed passwords for SIP, not
short-lived tokens. That is why each user has their own extension, and why it is deleted when they leave.

## Changes

**`Pondhawk.Phone` (version 0.2.0: the registration API changes)**
- Done: `PhoneLogin` (address, extension, domain, password, display name, sign-in id) and `IPhoneLoginSource`, which the
  app implements: `GetLoginAsync`, and `IsCurrentAsync` for step 3. `PhoneSignIn` registers with it, and asks for the
  login once more after a refusal (step 4), only trying a login that differs.
- Done: the address comes with the login (`RegistrationRequest.Server`). `WebRtcPhoneOptions.Server` stays, optional, for
  an app with one PBX.
- Done: the failure reason `InUseElsewhere`, shown as "In use on another computer".
- Done: every registration after the first goes through the provider, which asks first: the minute's check, JsSIP's
  renewal, a new connection after a dropped one, and the page waking up. JsSIP no longer registers by itself. If the app
  can't answer within 5 s, the phone registers anyway.
- The simulator can renew a registration (`RenewRegistrationAsync`), which asks the same question.

**`Pondhawk.Phone.Provisioning` (new, for the app's ASP.NET Core server)**
- Done: `AgentPhones.ProvideAsync(userId, name)` gives a user an extension, once; `RemoveAsync` takes it away. The app
  calls them when a user becomes, or stops being, an agent. The password is 32 random letters and digits, encrypted
  under a master key from the app's settings (P-14) before the app's store sees it. If saving fails, the extension is
  deleted again. Removing forgets the record first, then deletes the extension, so that a record can never outlive its
  extension and act on the next agent's. A password change that the store cannot save is undone on the PBX.
- Done: `IAgentPhoneStore`, which the app implements to keep the extension, the encrypted password and the newest
  sign-in with its user. Every server of the app must share it, and the same `Phone:MasterKeys`. Its writes are
  conditional (add only if absent, update only if present, replace a password only if unchanged), so the store
  decides races between servers. In Postgres: a table keyed by user id, and `UPDATE … WHERE`. Never write the whole
  record back.
- Done: `AddPhoneProvisioning` and `MapPhoneLogin`: `POST /phone/sign-in` gives the signed-in user's login;
  `POST /phone/sign-in/{id}/claim` makes it their newest sign-in once its phone has registered, so that a second tab
  blocked by the tab lock, or a phone that asks again after a refusal, takes nothing from the phone in use;
  `GET /phone/sign-in/{id}` says whether it still is the newest. Bad settings (`ws://`, `http://`, unusable master keys)
  stop the server at start. Both need the header `X-Pondhawk-Phone: 1`,
  so another site cannot sign the user's phone in and stop their open one. Neither is cached.
- Done, in `Pondhawk.Phone`: `HttpPhoneLoginSource`, the browser's side of those two addresses.
- Done: `AddPbxProvisioningService`, the client of the PBX's service (pondhawk-pbx `infra/provisioning/README.md`).
  Each request carries a proof of the server's AWS role: a signed `sts:GetCallerIdentity` that the PBX sends to AWS
  itself, with a new nonce each time. AWSSDK.Core only finds the role's credentials; the signing is `StsProof`, and AWS
  accepted it (`AWS_accepts_the_signature`, run by hand). `AgentPhones.ChangePasswordAsync` changes a password.
- When the user has no extension any more, `GET /phone/sign-in/{id}` answers 404: the phone then registers, is refused
  by the PBX, asks for its login once, gets none and stops, with the right reason.

**On the PBX (pondhawk-pbx, by issue)**
- The provisioning service: create with the right web phone settings, delete, list an app's range; each app's IAM role may
  only use its own range.
- A test range and a test role for this repo.

**Demo**
- A small ASP.NET Core server for the demo, so it can use the provisioning package. `serve.mjs` stays for the simulated
  and existing PBX checks.

## Steps

1. Issue on pondhawk-pbx for the provisioning service and the test range: pondhawk-pbx issue 16.
2. Done: the phone: login source, address in the login, one more try after a refusal, "in use elsewhere". Tested with the
   simulator.
3. Done: the provisioning package, tested against a fake PBX service, then against the real one.
4. Done: `samples/Pondhawk.Phone.Demo.Server` and its `check.mjs`, the four live tests of issue 16, all passed on
   2026-12-21 on the test range 900–919: a new extension registers at once, calls both ways and records; a second
   computer takes over; a create during a call leaves no gap (longest 62 ms without a packet); a delete ends the call
   and keeps the recording, and the open phone is refused once and stops; after a password change the open phone is
   refused once, gets the new login and registers. Results are on issue 16.
5. Release 0.2.0 of all three packages, after the owner says so.

## To settle

- Settled by the PBX (issue 16): a delete ends a call in progress; a full range is `409 range_full`; one app per PBX.
