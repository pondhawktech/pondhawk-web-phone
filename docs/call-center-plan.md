# Call center plan

Status: **decided with the owner 2026-12-20; all steps done; published as 0.1.0 on 2026-12-20.** Do not disturb, wrap-up, and call recordings that an app can
attach to its own records.

These are features for the apps we build. Their customers have agents and their own FreePBX or Asterisk. The Pondhawk PBX
never has agents; it is only where we test.

## Decisions

| # | Decision |
|---|---|
| C-1 | **FreePBX or Asterisk** is the only phone system to support. The browser code keeps what is specific to it in one place. |
| C-2 | A call refused by do not disturb or wrap-up **goes to the queue's next agent, never to an agent's voicemail**. |
| C-3 | **Wrap-up** starts after a connected call with an outside number, in either direction. Internal calls do not count. |
| C-4 | Wrap-up ends by **the Done button or the timer**: 60 seconds, with a button that adds 60. Each app can change the time or switch it off. |
| C-5 | Telling a PBX **queue** to skip an agent comes later. |
| C-6 | **The PBX records**, not the browser. |
| C-7 | **The app's policy** says whether recording is automatic, started by the agent, or off. Pause is always available. |
| C-8 | The notice to callers is part of the **queue's entry announcement**. |
| C-9 | Calls without that notice (outgoing, or direct to an agent) are **recorded only after the agent gives notice and presses Record**. This is the default, for places where everyone must consent; each app can change it. |
| C-10 | A recording **continues after a transfer**, to the end of the call. Transfers go to other agents, who know that calls are recorded. |
| C-11 | Recordings go to **the app's S3 bucket**. The app decides who may listen and how long they are kept. |
| C-12 | What is attached is **the app's own record**, such as a ticket or customer. No notes, outcome codes, time marks or transcripts. |
| C-13 | **One release.** Nothing is published until this is done. |
| C-14 | **Recording needs a PBX in AWS.** On any other PBX, recording is not supported; the rest of the phone works. |

## How it fits

**Availability** is a state in the phone: available, do not disturb, or wrap-up. It is in the snapshot and the events, so
the user interface and the app see the same thing. Like do not disturb today, it is not remembered across a reload.

**Recording** needs one id that the phone, the PBX and the app all know:

1. The PBX sends its id for an incoming call in a SIP header. For an outgoing call, the phone makes the id and sends it.
2. The phone shows the id on the call, and the app saves it with its record. The phone keeps no link itself (D-4).
3. The phone starts, pauses and stops recording with a SIP INFO message. It needs no server of its own. The app's
   settings say whether its PBX can record; if not, the phone shows no recording buttons.
4. When the call ends, a script on the PBX uploads the recording to
   `recordings/{yyyy}/{MM}/{dd}/{id}.wav`. The PBX knows nothing about tickets. It uses its
   EC2 instance role, so no keys are stored; the role may only add files under `recordings/`. A bucket in another AWS
   account also needs a bucket policy that allows that role.
5. The app finds the recording by its id. Until it is there, the app shows that it is being prepared.

## Checked on the PBX, read-only, 2026-12-20

- FreePBX already accepts recording requests from extension `110` (`one_touch_recording: true`). On and off use the same
  feature, `apprecord`, which is a **toggle**. A lost message would therefore leave the phone showing the wrong state, so
  the phone must learn the real state from the PBX, or use separate on and off features.
- The queue, announcement and call recording modules are installed and enabled.
- Do not disturb refuses with "temporarily unavailable". That a queue then tries its next agent is not tested.

## How wrap-up behaves

- It starts when an answered outside call ends **and no other call is live**. If the agent still talks to a colleague, it waits.
- A number with fewer than 7 digits is internal. A caller who hides their number counts as outside.
- The agent can make calls during wrap-up. An outside call made then starts the time again, but never shortens it.
- A refused call gets "temporarily unavailable", as with do not disturb. Do not disturb stays on when wrap-up ends.
- The app reads `Availability` and `WrapUp` from the snapshot, or the `WrapUpChangedEvent`. `WrapUp` names the call that ended.
- To change it: `new InProcessPhoneClientOptions { Coordinator = new() { WrapUp = new() { Duration = ... } } }`. Zero switches it off.
- Tested with the simulator only. Outside calls on the PBX are not tested yet.

## How recording behaves

The messages between the phone and the PBX are described in `infra/recording/README.md` of `pondhawk-pbx`.

- It is off until the app says `Recording = new RecordingPolicy { Enabled = true }`. The phone then shows Record once the PBX
  says that it can record the call, so on a PBX that cannot, no button appears.
- `StartsByItself` is the app's rule for calls that are recorded from the start. Choose only calls whose caller heard the
  announcement. It applies once to a call, so it never undoes an agent's pause.
- **The phone shows only what the PBX says.** With no answer in 2 seconds it shows "May be recording", and the agent can ask
  again. A pause that failed is an error on the screen.
- The app saves `call.Recording.Id` with its own record. After an attended transfer, the second agent's call gets the caller's
  id, so **read it when the call ends**, not when it rings. `Exists` says whether a file will follow.
- The file is `recordings/{yyyy}/{MM}/{dd}/{id}.wav` in the bucket, with the UTC day on which recording started. S3 shows
  it only once it is complete, so when it is there, the recording is finished.

Checked on the PBX 2026-12-20, with `110` calling itself: each request was confirmed in under 0.2 s, and the file in S3 did not
have the pause. With a second web phone, `111`: a queue call is recorded
by itself, the recording goes on after an attended and a blind transfer, the second agent can pause and resume it, and both
agents' apps keep the same id (`node check.mjs agents`).

With an outside number, 2026-12-21: the agent called a cell phone and pressed Record after telling them. The recording
started then, left out a 6 s pause, reached S3 as a `.wav` within 10 s with direction `outgoing`, and played in the demo.
Wrap-up started after the call, and adding 60 s and Done worked.

## Found in step 1, 2026-12-20

Test calls from extension `110` to the echo test and to itself. No PBX setting was changed.

- **The phone's request arrives.** A SIP INFO with `Record: on` or `off`, sent by JsSIP, starts FreePBX's recording feature from
  either side of a call. No extra server is needed for that.
- **FreePBX's own feature is not good enough.** It is off for `110` (`recording/ondemand: disabled`), on and off are one toggle, and
  it plays a beep or "access denied" to the agent.
- **"200 OK" proves nothing.** The PBX answers 200 when it refuses the request, and when nothing happens at all, as in a call to
  the echo test: these features work only between two connected people.
- **A recording must be attached to the caller's channel.** In a blind transfer, one on the caller's channel went on (16.7 s) and one on
  the agent's channel stopped at the transfer (6.7 s).
- **Pausing works** by stopping the recording and starting it again with the append option. The paused part is not in the file.
- An incoming call carries no id yet.

**So the PBX got a small recording service of our own.**

## Steps

1. **Done: prove recording.** On a test call, start, pause, resume and stop from a browser; send an id both ways; transfer, and see
   that the recording goes on. If SIP INFO is not good enough, the PBX needs a small service, and the plan changes.
2. **Done: PBX setup**, in [pondhawk-pbx issue 10](https://github.com/pondhawktech/pondhawk-pbx/issues/10): a test queue with an announcement, the id header, the
   upload script and a test bucket. Written so that a customer's FreePBX can use the same setup.
3. **Done: availability and wrap-up** in `Pondhawk.Phone` and the user interface. See below.
4. **Done: recording** in `Pondhawk.Phone`: policy, state and id, with the simulator doing the same.
5. **Done: user interface**: Record and Pause, a visible sign while recording, and the reminder to give notice.
6. **Done: demo**: a recording is attached to the caller's page and played back (`Recordings.cs`, `serve.mjs`). Published as 0.1.0.

Steps 2 and 3 do not depend on each other.

## To settle

- **Nothing raises an alarm** when the PBX's recording service is down or uploads fail. A customer's PBX needs one.
- Until C-5 is done, a queue goes on offering calls to an agent in wrap-up, and the phone refuses each one.
