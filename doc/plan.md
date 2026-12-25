# EdgePad: Architecture and Implementation Guide

A free Windows touchpad gesture tool. EdgePad is a working name.

## Features that set it apart

These go beyond what TouchEdge’s store listing highlights. Check other free tools before claiming any of them as unique.

| Feature | What the user gets | Version |
| --- | --- | --- |
| Per-app profiles | Edges change with the active app | 1 |
| Free-form zones | Draw, resize and split zones on a live touchpad preview | 1 |
| Practice mode | Shows what would fire without running it | 1 |
| Fullscreen auto-pause | No accidental triggers in games | 1 |
| Action chains | One gesture runs several steps | 2 |
| Modifier layers | Holding Ctrl or Alt gives a zone a second action | 2 |
| Shareable presets | Import and export JSON files | 2 |

## Technology

- C# on .NET 10 with WPF, plus a tray icon.
- Raw Input and the HID parsing API (HidP functions) to read finger contacts.
- NAudio for volume.
- WMI `WmiMonitorBrightnessMethods` for laptop screens, DDC/CI for external monitors.
- `SendInput` for shortcuts.
- System.Text.Json for settings in `%AppData%\EdgePad`.

No kernel driver is needed. Only Precision Touchpads are supported.

## Architecture

Data flows one way: **Input → Recognizer → Profile resolver → Action runner → Overlay**. The level controllers return hardware readings from before and after a verified write. The action runner publishes changed readings to a portable feedback buffer. On Windows, the live reader hosts one topmost, click-through WPF card on its own dispatcher and hides it 1.2 seconds after the latest change.

| Project | Responsibility |
| --- | --- |
| EdgePad.Input | Register for Raw Input (usage page 0x0D, usage 0x05, `RIDEV_INPUTSINK`) and emit contact frames |
| EdgePad.Core | Zones, gesture state machine, profiles. No Windows calls, so it is fully testable |
| EdgePad.Actions | Volume, brightness, keys, screenshot, app launch |
| EdgePad.App | Tray, settings editor, overlay, foreground app detection |

Core types:

- `ContactFrame`: timestamp and a list of contacts (id, x, y from 0 to 1, tip down, confidence).
- `Zone`: id and rectangle in 0 to 1 coordinates.
- `Binding`: zone, gesture (tap, double tap, hold, slide), action list.
- `Profile`: process name and bindings, with a default fallback.
- `IAction`: `Execute(delta)`.

The default brightness and volume zones occupy the outer 15% of the pad on each side and retain a full-height vertical axis. Zones are configurable. Overlapping custom rectangles use configuration order to choose the landing zone.

## Gesture rules

1. A gesture starts only if the finger first lands inside a zone.
2. A slide locks after about 4% travel along the zone’s long axis. Sideways movement cancels it.
3. A tap lasts under 200 ms and moves under 2%.
4. A second finger cancels the gesture.
5. Low-confidence contacts are ignored.
6. The profile is fixed when the finger lands.

Make every number a setting and tune it on real hardware.

## Known traps

- **Cursor lock during slides.** Raw Input delivers contact frames independently of the Windows mouse hook. The action runner requests a temporary `WH_MOUSE_LL` hook after a slide locks and its brightness or volume control opens. The hook filters movement from every mouse on the current desktop. Clicks, buttons, wheel events, and keyboard input pass through. The hook runs on its own Windows message thread with a 250 ms input heartbeat and a five-second maximum lease. It releases on lift, cancellation, input or action failure, pause, practice mode, reset, or shutdown. The test build enables it by default. `cursorLock.enabled` turns it off globally, and a binding can opt out with `lockCursor`. Test event ordering and pointer recovery on real hardware.
- **Clicks still happen.** A top-edge tap may also click whatever is under the cursor. Suppress that click, or default to double tap.
- **Multi-report frames.** Some touchpads split one frame across several reports. Reassemble using the contact count.
- **Admin windows.** `SendInput` from a normal process cannot control elevated apps. Document this rather than running as admin.
- **Slow brightness calls.** Run them on a background thread and keep only the newest value.

## Build plan for Codex

Do one milestone per task, and test on your laptop before the next.

1. **Reader.** A console app that prints live contacts. Done when positions match your finger.
2. **Recognizer.** Core state machine with unit tests using recorded frames.
3. **Volume and brightness.** Left edge brightness, right edge volume, cursor held still.
4. **Taps and shortcuts.** Screenshot (`Win+Shift+S`), app launch, custom keys.
5. **Tray and overlay.** Pause, start with Windows, on-screen level indicator.
6. **Visual editor.** Draw zones, assign actions, live finger dot, practice mode.
7. **Profiles.** Foreground app switching and fullscreen pause.
8. **Release.** Installer, GitHub releases, license and privacy note.

## First prompt for Codex

> Read this guide. Build milestone 1 only: a .NET 10 console app that registers for Precision Touchpad Raw Input using a hidden message window, parses contacts with HidP functions, handles multi-report frames, and prints id, normalized x and y, tip and confidence. Explain how to run it and stop.

## Before you release

- Test on at least three laptop brands.
- Expect SmartScreen warnings for an unsigned app.
- Collect no data and make no network calls in version 1.

## Frontend

The frontend is **WPF (XAML) on .NET 10 using the MVVM pattern**, with CommunityToolkit.Mvvm. It runs in the same process as the backend, so no web server or API is needed.

| Screen | Contents |
| --- | --- |
| Editor (main) | Touchpad drawing with zones and a live finger dot; side panel for gesture and action |
| Profiles | Global profile, per-app profiles, add from running apps |
| Settings | Sensitivity, edge width, start with Windows, fullscreen pause toggle, import and export |
| Overlay | Small volume and brightness indicator that never takes focus |
| Tray menu | Open, pause, exit |

## Backend and frontend split

| Owner | Projects |
| --- | --- |
| You | EdgePad.Input, EdgePad.Core, EdgePad.Actions |
| Friend | EdgePad.App (views and view models) |

Put this contract in EdgePad.Core first. The frontend uses only this, so your friend can work against a fake version before the backend is ready.

```csharp
public interface IEdgePadEngine
{
    event Action<ContactFrame> FrameReceived;
    event Action<GestureEvent> GestureFired;
    AppConfig GetConfig();
    void SaveConfig(AppConfig config);
    void SetPaused(bool paused);
    void SetPracticeMode(bool on);
}
```

Events may arrive off the UI thread, so the frontend must pass them through the WPF Dispatcher.

## Settings file

```json
{
  "version": 1,
  "pauseInFullscreen": true,
  "zones": [{ "id": "left", "x": 0, "y": 0, "w": 0.1, "h": 1 }],
  "profiles": [{
    "name": "Global",
    "process": null,
    "bindings": [{ "zone": "left", "gesture": "slide", "actions": [{ "type": "brightness" }] }]
  }]
}
```

A per-app profile overrides only the bindings it lists. Everything else comes from Global.

## Initial frontend prompt for Codex

> Read this guide. Create IEdgePadEngine, its data types and a FakeEngine that emits sample touches. Then build EdgePad.App in WPF with MVVM: the editor screen, settings screen and tray menu, using only the interface. Keep styles in one resource dictionary so they are easy to change.

## Final 3-day plan

This section replaces the earlier build plan and prompts. Paste this whole document into a new chat.

### Instructions for the assistant

> Guide me through this plan one step at a time. I write no code; Codex does. For each step, give me the exact Codex prompt, how to run it and what I should see. Wait for my result before moving on. If something fails, give me a prompt that fixes it. Plan details above (architecture, gesture rules, known traps, interface, settings file) still apply.

### Scope

**In, all required:** left and right slides, top tap and double tap, volume, laptop and external monitor brightness, screenshot, app launch, shortcuts, Global and per-app profiles, fullscreen pause toggle, tray, overlay, editor for drawing, resizing and splitting zones, practice mode, action chains, modifier layers, preset import and export.

**Rule:** no step is skipped or cut. If a step takes longer, the release date moves.

### Setup (1 hour)

1. Confirm Settings > Bluetooth & devices > Touchpad says precision touchpad.
2. Install the .NET 10 SDK, Git and Codex on Windows.
3. Create a GitHub repository and add this document as `docs/PLAN.md`.

Start every Codex task with: *Read docs/PLAN.md. Do only this step. Build, run the tests, fix errors, then tell me how to check it by hand.* Commit after each step that works.

### Day 1: input and core

| Step | Ask Codex to | Done when |
| --- | --- | --- |
| 1 | Create the solution, four projects, a test project, the interface and data types | It builds |
| 2 | Build a console touch reader with Raw Input and HidP, including multi-report frames | Live positions match your finger |
| 3 | Build the gesture recognizer and unit tests | Tests pass |
| 4 | Add left brightness and right volume | Slides change both |
| 5 | Hold the cursor still during slides with a mouse hook | Cursor stays put and normal use is unaffected |

Step 2 is the gate. Do not continue until it works.

### Day 2: actions and interface

| Step | Ask Codex to | Done when |
| --- | --- | --- |
| 6 | Add top tap and double tap actions and suppress the accidental click | Screenshot opens with no stray click |
| 7 | Add the settings file, Global and per-app profiles, fullscreen toggle | Changes survive a restart |
| 8 | Add action chains and modifier layers, with tests | One gesture runs several steps; Ctrl changes the action |
| 9 | Add external monitor brightness through DDC/CI | A supported monitor dims |
| 10 | Implement the engine behind IEdgePadEngine, including practice mode | The console app uses only the interface |
| 11 | Build the tray app and overlay | Gestures work with no console |
| 12 | Build the editor with zone drawing, resizing and splitting, plus profiles and settings screens | You can create and assign a new zone |

### Day 3: test and release

| Step | Ask Codex to | Done when |
| --- | --- | --- |
| 13 | Add preset import and export, rejecting invalid files | A preset works on a second laptop |
| 14 | Add start with Windows, a single-instance check and error logs | Works after reboot |
| 15 | Fix bugs from your test list | Sleep, resume, fullscreen and two-finger scrolling work |
| 16 | Publish a self-contained win-x64 installer with README, license and privacy note | Installs cleanly on another laptop |
| 17 | Test on at least three laptop brands and fix what fails | All features pass, or limits are written down |

Three days is the target, not a reason to skip testing.

## Working from an Intel Mac

This overrides the Windows setup steps above. Code on the Mac, build on GitHub, test on a friend’s Windows laptop.

1. On the Mac, install the .NET 10 SDK (x64), Git and the Codex CLI.
2. Keep EdgePad.Core on `net10.0` so its tests run on the Mac. Windows projects target `net10.0-windows`.
3. In step 1, have Codex add a GitHub Actions workflow on `windows-latest` that builds, tests and uploads a self-contained win-x64 zip.
4. Push, download the zip from the Actions run, and send it to your friend.
5. Your friend runs it and returns the log file and a screen recording.

For step 2 of the plan, the touch reader must save its output to a log file, including raw HID reports. Codex can then replay them in tests on the Mac.

The WPF app will not run on macOS, so every interface and gesture check happens on Windows.
