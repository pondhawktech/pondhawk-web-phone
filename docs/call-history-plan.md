# Call history: the phone's listener

The phone reports what happens; the host app decides what to keep. The phone keeps nothing and sends nothing.

Status: H-1 to H-8 and R-3 to R-6 built on 2026-12-21, and published as 0.3.0 on 2026-12-21. How to use them: the demo's
README, *Call history*.

## Decisions

| Id | Decision |
| --- | --- |
| H-1 | **The host registers an `IPhoneListener` service.** The phone calls `OnEventAsync(PhoneActivity)` once per event, in order. Typed events, one method, so that a new event breaks no host. Decided 2026-12-21. |
| H-2 | **Every call control event:** started (in or out), ringing, answered, held, resumed, muted, unmuted, recording on, paused, resumed, transfer started, completed or failed (blind or attended, and to whom), ended (how, with talk time). Each carries the call id, line, time and other party. Decided 2026-12-21. |
| H-3 | **Phone events too:** registered, refused, in use elsewhere, do not disturb on or off, wrap-up started, extended or ended. Decided 2026-12-21. |
| H-4 | **The ended event carries the call's quality** (packet loss, jitter, round trip), from WebRTC. Decided 2026-12-21. |
| H-5 | **Calls refused during do not disturb or wrap-up are reported**, so the history shows every call that reached the agent. Decided 2026-12-21. |
| H-6 | **`ReadEventsAsync` becomes internal.** The listener replaces it for hosts. Decided 2026-12-21. |
| H-7 | **Threading (Blazor WASM has one thread):** the phone never waits for the listener. A queue and one dispatcher task deliver the events in order. Nothing in the phone's path blocks (no `.Wait()`, `.Result` or locks). Events are immutable records. The listener runs outside the renderer: a component must use `InvokeAsync`. An exception is logged and the next event goes out. Dispose delivers what is queued, with a short limit. Decided 2026-12-21. Built differently in one point: a test cannot show a blocking wait, because on a server the library's `ConfigureAwait(false)` lets the awaited work finish on another thread. So `NoBlockingWaitTests` checks the packages' source for `.Wait()`, `.Result`, `GetResult()` and `Thread.Sleep` instead. |
| H-8 | **A listener that falls behind:** the queue holds 10,000 events, then drops the oldest, and sends `ListenerFellBehind(dropped)` when the listener catches up. Decided 2026-12-21. |

## Other decisions from the review's opportunities

| Id | Decision |
| --- | --- |
| R-1 | **No reconcile.** The phone knows only its own extension. Orphans on the PBX are named in the server's log and deleted by hand. Decided 2026-12-21. |
| R-2 | **No phone reports to the app's server.** The phone makes its events available (H-1); the host gathers and saves what it wants. Decided 2026-12-21. |
| R-3 | **Trim the public API in 0.3.0**: types no app needs become internal, and CI fails on a breaking change to what stays public. Decided 2026-12-21. Built with the public API analyzer (`PublicAPI.*.txt` in each package) rather than package validation, which would need CI to read the private feed: any change to the public API fails the build until the files record it. 152 public types in `Pondhawk.Phone` became 91, of which 27 are new (the events and the set-up). |
| R-4 | **`AddWebPhone("/phone/")`** sets up the client, the sign-in, the login source, the UI and the listener in one line. Decided 2026-12-21. |
| R-5 | **Browser notification for a call while the tab is hidden**, opt-in by the app. Decided 2026-12-21. |
| R-6 | **Keyboard shortcuts** for answer, hang up, mute and hold, set by the app. Decided 2026-12-21. Built as `SoftPhone`'s `Shortcuts` parameter, with `PhoneShortcuts.Default` (Alt+Shift+A, X, M, H). R-5 is its `NotifyCalls` parameter. |
| R-7 | **Not now:** translations, CI pinning, queue pause. Decided 2026-12-21. |
