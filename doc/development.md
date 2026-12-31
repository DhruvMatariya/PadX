# Developing PadX

Start with [build and test commands](../CONTRIBUTING.md). The portable targets run the recognizer, replay, configuration, presentation and installer transaction tests on macOS or Windows. Use Windows for WPF, Raw Input, device actions and installer acceptance.

## Where code runs

| Project | Responsibility |
| --- | --- |
| PadX.App | WPF views and MVVM state, navigation, tray, configuration edits and Reader ownership |
| PadX.Reader | Windows capture, gesture execution, foreground detection, overlays and portable replay |
| PadX.Input | Windows Raw Input registration and HidP extraction |
| PadX.Input.Processing | Portable contact validation, report reassembly and capture replay |
| PadX.Core | Recognition, configuration, profile and binding resolution, action contracts and scheduling |
| PadX.Actions | Core Audio endpoint volume and WMI display brightness |
| PadX.Setup | Per-user installer, removal and directory replacement |
| PadX.Core.Tests and PadX.App.Tests | xUnit tests for portable code and controlled failure scenarios |

Run the desktop from the repository root on Windows with the .NET 10 SDK.

```powershell
dotnet run --project src/PadX.App/PadX.App.csproj -c Release -f net10.0-windows10.0.19041.0
```

The desktop acquires a per-user, per-session mutex before creating the service provider. A second copy can activate the owner only when its installation folder and module build match. Desktop services share one configuration manager. Dispatch view-model updates on the UI thread and unsubscribe on disposal. Closing to the tray keeps Reader active.

## Reader lifecycle and trust boundaries

- Resolve `reader/PadX.Reader.exe` relative to the desktop. Check the path, reparse points and managed assembly name and version before launch. The managed child uses redirected streams. READY follows input registration. Correlate reload and pause responses by request ID and verify the requested configuration revision.
- Restrict diagnostic and clipboard pipes to the current user. Verify the live child PID and session on the desktop and the desktop PID, creation time and session in Reader. Revoke access on child disposal. These checks assume a trusted installation and account. Keep clipboard content on the desktop. Protocol line limits in UTF-16 units are 160 for control requests, 4,096 for child output, 96 for clipboard commands, 16 for clipboard replies and 262,144 for touch diagnostics.
- Preserve bounded protocol reads, action queues and single outstanding UI updates. Capture overflow stops capture. Presentation output can drop samples. Keep required control acknowledgements separate from optional diagnostics. Hiding the desktop reduces diagnostic frequency while recognition continues.
- Unexpected exits have three retries after 1, 2 and 4 seconds. A minute of continuous readiness replenishes the budget. Preserve manual pause across restarts. On exit, cancel retries, flush settings and close child stdin. Only the owned child may be terminated after the shutdown timeout.
- The Reader holds a session lease under `%TEMP%\PadX`. Sign-in startup uses the current user's Run value with a quoted executable and `--startup`. Recheck registration after relocating a portable installation.

## Editing and persistence

Validate the [V2 schema and cross-field rules](plan.md) before activation. A sharing review pins both the parsed document and original applied snapshot. The preset library locks GUID-named files and checks revisions before changes. Display names never become paths.

`ConfigurationApplication` serializes desktop commits and Reader acknowledgements. `ApplyAndSaveIfCurrentAsync` checks the draft baseline and observed disk revision, saves under the storage lease, then activates and publishes the complete snapshot. A rejected write leaves the previous snapshot active. A failed live reload is separate from a failed save. Reader validates the saved file independently. See [storage and recovery](configuration-compatibility.md).

## Capture and replay

Exit PadX from the tray before standalone Reader tests. In Windows PowerShell, use a new private capture destination. Record single and simultaneous contacts, lifts and reversals. Stop with Ctrl+C.

```powershell
dotnet run --project src/PadX.Reader -c Release -f net10.0-windows -- capture padx-touchpad-test.jsonl
```

The JSON Lines file contains device identifiers, report metadata, raw HID bytes and decoded frames. Keep it private. Replay on macOS or Windows with the same file.

```sh
dotnet run --project src/PadX.Reader -c Release -f net10.0 -- replay padx-touchpad-test.jsonl
```

Check contact IDs, normalized coordinates, tip and confidence, timestamps and frame completeness. Replay exercises processing without testing registration or physical hardware.

## Gesture recognition

Create one `GestureRecognizer` per device and feed it ordered `ContactFrame` instances through `ProcessFrame`. For each new contact, it captures the first containing zone in configuration order and snapshots the effective profile supplied by the caller. The long axis is horizontal for square zones. A slide can continue across zone boundaries and emits signed incremental movement after its initial lock event. A hold emits once on a confirming down frame. A tap requires an explicit release from the same contact ID.

| `GestureThresholds` setting | Default |
| --- | --- |
| `TapMaxDuration` | Under 200 ms from landing to release |
| `TapMaxMovement` | Under 2% straight-line displacement from landing at every sample |
| `DoubleTapInterval` | Under 300 ms between releases |
| `DoubleTapMaxDistance` | At most 5% between landings |
| `HoldDuration` | At least 500 ms from landing |
| `HoldMaxMovement` | Under 2% from landing at every sample |
| `SlideMinMovement` | At least 4% along the long axis |
| `SlideMaxCrossAxisMovement` | Under 2.5% across the axis |
| `MaxFrameGap` | At most 250 ms between frames during a tracked gesture |

A double tap requires nearby landings in the same zone and binding context. A single tap waits through the double-tap window when the landing profile binds double tap or when no profile is supplied. Call `AdvanceTime` on the frame timeline to release a deferred tap during idle periods.

After a locked slide ends with a lift or a complete empty frame, a new landing within 150 ms and 5% normalized distance in the same zone and binding context can lock after 2% travel by default. The new slide starts from a fresh origin with the usual sensitivity. If one frame contains both the old finger lifting and a new finger landing, PadX finishes the locked slide before processing the landing.

A second confident finger, a replacement contact ID without a release, missing or invalid input, or a gap while tracking cancels the active gesture. Low-confidence contacts contribute neither motion nor releases. Use `Reset` on disconnection or when starting a new capture session. The replay integration test feeds reconstructed frames to the same recognizer on macOS and Windows.

At landing, use the first enabled matching application profile by executable basename or packaged application ID, ignoring case. Fall back to the default for unknown or inaccessible foreground identity. Keep the selected profile until release. Missing or disabled bindings in a matched profile stay inactive. A directional slide resolves once at lock. Reversal adjusts the same action.

The action worker reads the current level on each slide. With factory bindings, up increases the level and down decreases it. The lock sample starts the slide without changing the level. After lock, each signed movement is divided by the zone’s usable long-axis length (its length minus the 4% pad-travel lock threshold) and multiplied by `sensitivity`. The default of 500 percentage points per usable axis length covers the full range in 20% of that length, about 23% of the pad from touchdown on the default full-height zones. The worker folds queued movement into the latest target while preserving reversals at the limits. On a normal lift it applies the final queued target. Cancellation drops pending movement. An operating-system call already in progress can still finish.

## Windows control diagnostics

From the bundled `reader` folder, run `./PadX.Reader.exe control --practice` to check recognition without level changes. Use `control --paused` to start paused. The standalone controller uses the first device that supplies a frame. It can fall back to built-in controls if V2 cannot load. Use `control --config settings.json` only with a V1 file.

### Cursor lock during slides

PadX enables cursor lock by default. After a slide crosses the normal lock threshold and its brightness or volume control opens, PadX attempts to suppress mouse movement on the current Windows desktop. This includes a physical mouse. Buttons, clicks, wheel events, and keyboard input continue to work. The reader reports whether the lock was acquired or the hook failed. The brightness or volume slide can continue if hook installation fails.

PadX releases the lock on lift, cancellation, input errors, pause, practice mode, action failure, reset, or shutdown. A missing input heartbeat releases it after 250 ms. A five-second cap releases it even if a device continues sending down frames. After either timeout, lift and start a fresh slide to acquire another lock. Press **Ctrl+C** to stop. Windows can silently remove a low-level hook, which restores movement immediately and may leave PadX without a corresponding Windows notification.

Add `"cursorLock": { "enabled": false }` at the root of a version 1 settings file and run `control --config settings.json` to disable cursor lock. With the global option enabled, add `"lockCursor": false` to an individual action entry to opt its binding out. Capture, replay, and direct level diagnostics run without a mouse hook.

### Diagnose volume or brightness without touchpad input

From the extracted Windows Reader folder, omit the percentage for a read-only check. Commands with a target change real hardware levels.

```powershell
.\PadX.Reader.exe level volume
.\PadX.Reader.exe level volume 50
.\PadX.Reader.exe level brightness
.\PadX.Reader.exe level brightness 50
.\PadX.Reader.exe control
```

Omit the percentage to read the current level. Choose a target different from the current level for a write test. Volume diagnostics name the default multimedia playback endpoint and show `before`, `requested`, and `after`. Compare that endpoint and its level with Windows Sound settings. If the default output changes during a slide, lift your finger and start a new slide on the new endpoint. Brightness diagnostics show the same three readings and whether the WMI provider supplied a return status.

To compare the brightness write with PowerShell on the laptop, use the same active monitor instance, a zero timeout, and a byte-valued target:

```powershell
$monitor = Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightnessMethods |
    Where-Object Active | Select-Object -First 1
$result = Invoke-CimMethod -InputObject $monitor -MethodName WmiSetBrightness `
    -Arguments @{ Timeout = [uint32]0; Brightness = [byte]50 }
$result | Format-List *
Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorBrightness |
    Where-Object { $_.InstanceName -eq $monitor.InstanceName } |
    Select-Object InstanceName, CurrentBrightness
```

PadX accepts an omitted `ReturnValue` when a fresh reading from the same monitor confirms the target. It reports an explicit WMI failure or a target the monitor does not confirm.

## Performance and release testing

Run `dotnet run -c Release --project tools/PadX.Perf` for a synthetic workload. Compare repeated runs under the same SDK and machine conditions. These measurements do not establish Windows input latency.

For opt-in Reader timing, set `$env:PADX_PERF = '1'` in PowerShell before launching a fresh desktop. Remove the variable from the shell after launch. The child inherits it. Compare cumulative sample differences for the same PID and visibility state. Inspect CPU, private bytes, handles, queues, dropped diagnostics and overlay reuse. Restart without the variable for comparison. See the [acceptance checklist](release-candidate-checklist.md).

The [Windows CI workflow](../.github/workflows/ci.yml) runs the solution tests. Manual release packaging builds the desktop and Reader, verifies runtime manifests and versions, then embeds the ZIP and removal tool. Setup stages a complete sibling folder and swaps it with rollback on registration errors. Removal checks current files against the inventory before deleting them. Never merge installations. Use [setup recovery](setup.md) if interrupted.
