# PadX

PadX is a Windows Precision Touchpad gesture customization app built with C#, .NET 10, WPF, and MVVM. The Windows console can capture touchpad reports or use edge slides to adjust laptop brightness and system volume.

The [architecture plan](doc/plan.md) describes the intended features and implementation milestones.

On Windows, `control` loads v2 profiles from `%APPDATA%\PadX\configuration.v2.json`. If the store is missing or unusable, the reader reports the path and uses its built-in edge controls in memory. `control --config settings.json` remains the explicit version 1 path. [Configuration execution and startup](doc/plan.md#milestone-5c--configuration-driven-gesture-execution)

## Performance verification

See the [7A audit and reproducible synthetic measurements](doc/performance-audit.md) and the [Windows laptop test guide](doc/windows-7a.md). Set `PADX_PERF=1` before launching a fresh desktop to enable local Reader timing summaries. Normal launches have sampling disabled.

## Installation and upgrades

For the unsigned 7D release candidate, see [Windows setup, upgrade and removal](doc/setup.md) and the [integrated acceptance checklist](doc/windows-7d.md). Build the installer and portable fallback with `python3 tools/package-windows.py`.

Extract the complete Windows x64 ZIP and launch `PadX.App.exe`. Exit any older copy from the tray first. See [installation and packaging](doc/installation-and-upgrades.md), [configuration compatibility and recovery](doc/configuration-compatibility.md) and the [Windows 7C checklist](doc/windows-7c.md).

## Getting started

On Dashboard, expand **Get started** to return to setup at any time. Start Reader and check for **Touchpad connected**. Use the default layout or pick an installed app, save a profile, and open **Configure gestures**. Choose a zone, swipe direction, action and operation, then **Apply and Save**. Open **Test Touchpad** to see finger IDs, positions, trails, current zones and recent activity. Skip or finish setup to remember your preference. Setup uses its own local marker and never creates or resets your gesture settings.

**Live Test** observes normal Reader operation, including real level changes. **Configuration Test** offers a read-only prediction for the selected saved profile, zone and direction. For a physical test, lift all fingers and wait for **Preview only** before swiping. Reader suppresses actions and cursor lock for new contacts in confirmed preview. Physical contacts follow the foreground app. The dropdowns only change the prediction. Leaving the page or disconnecting diagnostics restores normal handling for subsequent contacts. If the preview is waiting or disconnected, normal gestures can still run.

Store apps are matched by the Windows application ID when available. Windows may hide an app or expose a host process without that identity. Entries with insufficient identity information are marked unavailable. Update PadX and Reader together to use packaged profiles.

Each swipe direction has a separate assignment. Earlier V2 shared slides remain effective until overridden. Choose **Use zone default** to inherit a shared action or **Unassigned** to explicitly block it. There is no automatic rewrite of existing profiles.

[Milestone 6I status and Windows verification checklist](doc/windows-6i.md)

## Projects

| Project | Responsibility | References |
| --- | --- | --- |
| `PadX.Core` | Platform-independent models, action and engine contracts, and gesture recognition | — |
| `PadX.Input` | Windows Raw Input and HidP decoding for Precision Touchpads | Input.Processing |
| `PadX.Input.Processing` | Portable report validation, frame reassembly, and capture replay | Core |
| `PadX.Reader` | Windows capture and slide control, plus cross-platform replay | Input and Actions (Windows target), Input.Processing |
| `PadX.Actions` | Windows master volume and built-in display brightness controls | Core |
| `PadX.App` | WPF shell, configuration dashboard, and Zone Editor | Core and Windows Actions |
| `PadX.Core.Tests` | xUnit tests for Core and portable touchpad processing | Core, Input.Processing |
| `PadX.App.Tests` | xUnit tests for desktop navigation and presentation state | App's portable target |

The desktop shell uses the V2 configuration manager and starts a bundled Reader for live touchpad control. The dashboard shows configuration and Reader status, with Start, Stop, and Restart controls. Its read-only preview shows the default profile. [Reader lifecycle and gesture editor architecture](doc/plan.md#milestone-6d--gestures-actions-and-desktop-reader)

### Edit touchpad zones

Open **Zone Editor** to add, rename, enable, disable, or delete zones in a draft of the selected profile. Use **Editing profile** to choose which layout to change. Select a zone on the map or in the list. Drag its body to move it, drag an edge or corner handle to resize it, or type normalized X, Y, width, and height in **Zone properties**. Coordinates run from 0 to 1 from the top left. New zones use a minimum width and height of 0.02. Existing smaller zones can keep their current dimensions. Press **Esc** during a drag or resize to restore the starting rectangle.

**Apply and Save** validates the draft, saves it, and updates the desktop and its running Reader. Switching profiles with unapplied edits asks for confirmation. If a newer configuration conflicts with the draft, **Load Active Layout** offers to discard it. **Restore Default Zones** prepares the built-in layout for review, including after custom zones have been saved. Matching zones keep compatible assignments. Review the confirmation before replacing custom zones or removing incompatible assignments. [Zone Editor architecture](doc/plan.md#milestone-6c--zone-editor)

### Configure gestures and actions

Open **Gestures & Actions**, choose the profile and zone, and select a gesture. **Volume** or **Brightness** on a direction overrides the shared slide. **Unassigned · do nothing** blocks that direction, as does disabling its assignment. Choose **Use zone default** to let the shared slide take over. Hold assignments remain stored only. Volume and brightness currently run on slides. **Restore Default Assignments** prepares the selected zone’s factory bindings in the draft.

**Tap shortcuts.** Choose **Single tap** or **Double tap → Keyboard Shortcut → Record Shortcut**. Press the combination or use the key picker for combinations intercepted by Windows. Confirm, then **Apply and Save**. A tap sends keys to the focused app after release. With double tap assigned, allow 300 ms for the second release. Practice mode and confirmed Configuration Test suppress actions. Release held modifiers before tapping. Windows can block simulated input into elevated apps.

**Clipboard History.** Use the bundled desktop and Reader on Windows 10 version 2004 or later, including Windows 11. Enable history in Windows Settings → System → Clipboard and enable **Allow Clipboard History gestures** in PadX Settings. Then assign **Clipboard History** to each desired swipe. For **Slide left** and **Slide right**, create a wide horizontal zone in Zone Editor, for example along the top. Tall zones offer **Slide up** and **Slide down**. Choose **Previous item** or **Next item** independently for each swipe. Left and up default to previous, right and down to next. Save again. Slide to open the preview, reverse to move back through the list, and lift to copy the highlighted text or bitmap image. Paste yourself with Ctrl+V. After copying, the bottom-right history panel stays open for five seconds. Hover to keep it open, scroll to browse, or use the × to remove a row from Windows history. Image thumbnails are decoded in memory only. Touch with a second finger to cancel. Speed defaults to 12 rows per usable zone length and accepts 1–50. PadX selects the original Windows history item without saving an image file. Other formats, including files, are labelled as unsupported.

**Settings → Clipboard history → Manage clipboard** lets you refresh the list, remove an item, or clear all listed items after confirmation. These changes affect Windows history across apps. Optional 24-hour cleanup removes each item once it reaches 24 hours, including older items already present when enabled. Pinned items may also be deleted. PadX checks every minute while running and on activation, and catches up on launch if Windows grants access. This device-local preference is separate from gesture settings.

History gestures are off by default. PadX reads Windows history on demand and displays short previews that may contain sensitive text. It keeps no history database and sends no clipboard content to Reader or diagnostics. Windows may deny background access, including when another app has focus. PadX shows a notice and leaves the clipboard alone on denial. Native behavior still needs Windows verification.

For a directional Volume or Brightness slide, choose **Increase** or **Decrease** under **Operation**. For example, on a horizontal zone set Left to Volume / Increase and Right to Volume / Decrease, or swap the two operations. Existing configurations and shared slides use Left and Up to increase, Right and Down to decrease. Reversing during a swipe reverses the current adjustment. Update the desktop and Reader together before using explicit operations.

For level controls, leave sensitivity blank to inherit from the zone, profile, global settings, or built-in default, in that order. Sensitivity uses percentage points per usable zone length. Each binding can also set level limits, override feedback, and configure cursor locking subject to the global cursor-lock setting.

**Apply and Save** waits for the desktop-owned Reader to acknowledge the saved revision. If Reader is stopped, the next start loads it. If live sync fails after saving, PadX retries automatically while Reader is running. The Dashboard provides **Reader diagnostics → Restart Reader** for recovery.

**Reset Selected Gesture** restores only the selected assignment. A direction can inherit its original factory shared action if that shared action is still in use. If the shared action has been customized, Reset restores the factory action for the selected direction without changing the shared assignment. Other unapplied edits remain in the draft. **Reset Draft** still discards unapplied edits across the editor.

### Manage application profiles

Open **Application Profiles**, search for an app and select it. Choose **New Profile** to use its name and matching rule, or select an existing profile and use **Add selected app**. Repeat for additional apps. Give the profile a name. Use **Advanced → Browse for executable** for portable Windows apps or **Refresh** after installing software. You can also type a basename under the manual entry option. New profiles copy the current applied default layout and assignments. Each gets a stable ID that stays the same when renamed. Select **Apply and Save** to save profile changes before editing its zones and actions in the other pages. Profile metadata, zones, and assignments are all part of the same V2 configuration.

Names match the foreground executable exactly, ignoring case. Use a browser’s executable to match websites running in it. The manager prevents new duplicate rules. If a loaded V2 file already contains duplicates across profiles, the first enabled match in list order wins. An unknown, inaccessible, or unmatched executable uses the always-enabled default fallback. Disabled profiles stay editable. Confirming **Delete Profile** immediately saves the deletion and syncs Reader. Other draft edits stay unsaved. Deleting a new unsaved profile only discards that draft.

Applied profiles appear in the selectors without restarting. If a selected profile is removed, clean editors return to the default. Declining to discard a deleted profile’s unsaved edits keeps a detached draft with saving blocked. Clean editors follow the last selected saved profile when navigating between the profile and editing pages. An editor with an unapplied draft keeps its current selection until you apply it or confirm a profile switch. Dashboard always previews the default layout. After an acknowledgement, the next contact uses the newly saved profile configuration. A contact already down finishes using the configuration it started with.

### Presets and sharing

Open **Settings → Presets & sharing → Manage presets…**. Let automatic settings saves finish first. Apply any zone, profile or gesture drafts you want to include.

- **Save current as preset** captures all applied V2 settings. Enter a unique name and optional description. Select a preset by typing its name in the list. Rename or delete it here. Deletion requires confirmation and leaves the active configuration alone.
- **Review preset** or **Review factory defaults** shows what would replace the entire configuration. Factory defaults also remove application profiles. Save a preset first if you want to return to your layout.
- **Export configuration** writes the applied snapshot as a new UTF-8 JSON file with a `.padx` extension. Choose a new local filename. Send that file to another user with a compatible PadX desktop and Reader. Check labels, application identifiers and shortcuts for private information before sharing. The file is plain text.
- **Import configuration** opens a local `.padx` file for review. Inspect counts, app matches, settings, warnings and shortcuts. Cancel leaves everything unchanged. **Apply and save** asks for confirmation before replacing all profiles, zones and preferences. Gestures already underway finish with their previous settings.

Presets live under `%APPDATA%\PadX\Presets`. Local descriptions, diagnostic data, clipboard contents, Windows cleanup preferences and runtime state stay out of exports. File sharing requires V2. Legacy V1 remains available through Reader’s explicit configuration switch. See [validation and compatibility](doc/plan.md#milestone-6j--presets-and-sharing) and the [Windows checklist](IMPLEMENTATION_STATUS.md).

### Global Settings

Settings covers brightness and volume sensitivity, on-screen feedback, cursor lock, fullscreen auto-pause, practice mode, and desktop launch preferences. Settings saves valid changes automatically. Restore global defaults saves the built-in values after confirmation and keeps profiles and assignments. Opening minimized and starting Reader automatically apply the next time PadX opens. PadX loads saved settings on every launch.

With fullscreen auto-pause on, the foreground fullscreen window blocks new gestures. A gesture in progress can finish. Leave fullscreen and lift your finger before starting another gesture. Dashboard displays the pause reason. The desktop confirms the saved configuration revision when Reader starts.

### Run PadX in the background

Extract the full ZIP into a stable folder and run `PadX.App.exe`. In **Settings → Reader and startup**, enable **Start PadX with Windows** for sign-in launch. Leave **Start Reader when PadX opens** on for gestures. Sign-in always starts hidden. **Open PadX minimized** also hides the window on manual launch. A second launch opens the existing window.

Minimize or close the window to keep gestures running. Turn off **When I close PadX, minimize it to the system tray** for exit on X. Double-click the PadX icon (check notification overflow) to restore your window. Single-click opens configured level controls or the window. Right-click for Open PadX, Pause/Resume Gestures, Practice Mode, Restart Reader, Settings and Exit PadX. Turning off tray status hides routine status text while keeping the icon and failure information accessible.

Manual pause lasts across Reader restarts within this desktop session. Resume still respects fullscreen rules. Practice Mode saves through Settings and applies to fresh contacts. Automatic recovery defaults on and tries after 1, 2 and 4 seconds following an unexpected exit. After three unsuccessful attempts use Restart Reader. **Exit PadX** stops both processes and leaves sign-in preferences intact.

Startup uses one per-user Run value. Settings checks registration at launch. After moving the folder, run the new executable and use **Repair startup registration** if prompted. Windows startup policy or Task Manager can still prevent a registered program from running. Disable startup before deleting the ZIP installation. Presets and imports retain local sign-in consent.

See the [Windows background checklist](IMPLEMENTATION_STATUS.md#6k-windows-acceptance-checklist) for verification.

### Verify live sync on Windows

1. Extract the whole Windows x64 publish output, including `reader/`. Open PadX. At normal, maximized, and minimum widths, visit Dashboard, Zone Editor, Gestures & Actions, Application Profiles, and Settings. Check button and dropdown contrast, dialog readability, tab focus, and that controls stay within the window.
2. In Zone Editor, move a zone, switch profiles, and check that declining the discard prompt keeps the draft while accepting it discards the edit. Apply and Save a custom layout, then use Restore Default Zones. Check that the factory layout appears in the draft and takes effect only after Apply and Save.
3. In a normal foreground window without a separate application profile, verify default left Up and Down adjust brightness. Assign only **left Up → Volume**, switch zones and back, then Apply and Save. Confirm Reader acknowledges the revision and check in Task Manager that the Reader PID stayed the same. Swipe up and down with fresh contacts. Up must change Windows master volume and Down must still change brightness. Select explicit Unassigned for Up and repeat. Then select Use zone default and repeat. Use Reset Selected Gesture for left Up and confirm the next swipe adjusts brightness with the same Reader PID. Check the right zone separately.
4. Enable feedback and cursor lock and compare both overlays with the Windows volume and brightness values. Check that the pointer releases on lift and on cancellation.
5. Enable fullscreen auto-pause and use Apply and Save. In a browser, use F11 to enter and exit fullscreen. New gestures should be suppressed in fullscreen, a slide underway should finish, and fresh contacts should resume after exit. Switch foreground apps and repeat on a second display if available. Check the Dashboard pause reason on a second display without changing focus, or inspect the transition in Reader diagnostics after switching back.
6. Verify manual Start, Stop, and Restart. Disable automatic Reader start and enable minimized launch, then use Apply and Save. Choose **Exit PadX** in the tray and confirm its Reader exits. Reopen and check that PadX starts minimized and Reader stays stopped until started manually. Restore the launch settings after the test.

7. Create a profile for a known executable such as `notepad.exe`. Assign left Up to Volume in that profile and keep Brightness in the default. Confirm the revision and unchanged Reader PID, then compare fresh swipes in both foreground applications. Switch the foreground during a held contact and try again after lifting. Disable the profile and confirm the default takes over. Re-enable it, restart Reader from Dashboard, and confirm the saved rule and assignment still work. Delete the test profile after confirming.

For a missing volume adjustment, open **Dashboard → Reader diagnostics** and select **Refresh Reader output** after swiping. Check the saved configuration path, the zone and direction selected at slide lock, and the endpoint name and requested versus observed master-volume levels. The overlay uses the observed level. A device may keep its current level for small requests, particularly if it uses coarse steps.

## Build and test

Install the .NET 10 SDK. From the repository root on Windows, run:

```sh
dotnet restore PadX.sln
dotnet build PadX.sln --configuration Release --no-restore
dotnet test PadX.sln --configuration Release --no-build
```

Run the shell on Windows:

```sh
dotnet run --project src/PadX.App/PadX.App.csproj --framework net10.0-windows10.0.19041.0
```

The welcome animation currently replays on every launch for testing. Click or press a key to skip it. Before release, limit playback to the first launch for each Windows user on each device.

Run the platform-independent tests on Windows or macOS:

```sh
dotnet test PadX.sln
```

[Windows CI](.github/workflows/ci.yml) builds and tests the solution on `windows-latest`. The `PadX-win-x64` artifact downloads as a ZIP containing the self-contained app. Extract the ZIP on Windows and open `PadX.App.exe`.

Keep the `reader` directory alongside the desktop executable. The Dashboard shows **Running** after Reader confirms Windows Raw Input registration. To verify hardware, confirm the right-edge volume and left-edge brightness slides on an actual Precision Touchpad. Stop and restart Reader from the Dashboard, then choose **Exit PadX** in the tray and verify that its child Reader exits. The separate reader artifact and CLI are still available.

```powershell
dotnet publish src/PadX.App/PadX.App.csproj -c Release -f net10.0-windows10.0.19041.0 -r win-x64 --self-contained true -o artifacts/win-x64
```

## Capture live touchpad input on Windows

Run this from the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet run --project src/PadX.Reader/PadX.Reader.csproj --framework net10.0-windows -- capture padx-touchpad-test.jsonl
```

For a laptop without the SDK, extract the `PadX-Reader-win-x64` CI artifact and run this from the extracted folder in PowerShell:

```powershell
.\PadX.Reader.exe capture padx-touchpad-test.jsonl
```

1. Use a local Windows session and confirm the built-in Precision Touchpad is enabled in **Settings > Bluetooth & devices > Touchpad**.
2. Start the reader and look for a touchpad device line with its vendor and product IDs and a decodable report layout. Move one finger from side to side and top to bottom. Check that X and Y move in the expected direction and stay within 0–1.
3. Place two or three fingers on the pad, move them, then lift them one at a time. Check that each complete frame shows distinct contact IDs and that lifts show `tip=up`. Try the same motions with another window in focus to check background capture. For a removable touchpad, reconnect it and repeat the test.
4. Press **Ctrl+C** to close the log. Return `padx-touchpad-test.jsonl` and a short recording showing the test. If no contacts appear, return the log and any console diagnostics anyway.

## Replay a capture on macOS or Windows

```sh
dotnet run --project src/PadX.Reader/PadX.Reader.csproj --framework net10.0 -- replay padx-touchpad-test.jsonl
```

The versioned JSON Lines capture includes UTC timestamps, HID device paths and IDs, per-report packet metadata, Base64 HID bytes, and completed contact frames. Replay reads the bytes with the device layout recorded during capture. The native HID parser is only used during Windows capture. Tests use synthetic packets to verify decoding and reassembly. Hardware compatibility requires a Windows capture from an actual device.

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

A second confident finger, a replacement contact ID, missing or invalid input, or a gap while tracking cancels the active gesture. Low-confidence contacts contribute neither motion nor releases. Use `Reset` on disconnection or when starting a new capture session. The replay integration test feeds reconstructed frames to the same recognizer on macOS and Windows.

## Test slide control on Windows

From the repository root, with the .NET 10 SDK:

```powershell
dotnet run --project src/PadX.Reader/PadX.Reader.csproj --framework net10.0-windows -- control
```

Or extract the `PadX-Reader-win-x64` CI artifact and run its self-contained executable:

```powershell
.\PadX.Reader.exe control
```

1. With the laptop's built-in display active, start at moderate brightness and volume. Land in the leftmost 15% of the touchpad and slide up and down. Repeat in the rightmost 15%. The feedback card should show the hardware-confirmed brightness or volume near the bottom of the primary screen and hide about 1.2 seconds after the last change.
2. Start a slide, add a second finger, and then move the original finger. Adjustments should stop and the pointer should move again. Lift both fingers and verify that a fresh slide works.
3. Press **Ctrl+C**, then repeat with `control --practice` and with `control --paused`. Practice prints detected bindings without adjusting levels. Paused mode skips recognition and hardware writes.
4. To check failure handling, try the left edge on a device without supported built-in WMI brightness. The console should report the failure and the right edge should still control an available audio endpoint.

The action worker reads the current level on each slide. Up increases the level and down decreases it. The lock sample starts the slide without changing the level. After lock, each signed movement is divided by the zone’s usable long-axis length (its length minus the 4% pad-travel lock threshold) and multiplied by `sensitivity`. The default of 500 percentage points per usable axis length covers the full range in 20% of that length, about 23% of the pad from touchdown on the default full-height zones. The worker folds queued movement into the latest target while preserving reversals at the limits. On a normal lift it applies the final queued target. Cancellation drops pending movement. An operating-system call already in progress can still finish.

For version 2, use the [configuration example](doc/padx-configuration-v2.example.json) as a starting point for `%APPDATA%\PadX\configuration.v2.json`, then restart `control`. A directional slide chooses its action once at lock, and a reversal adjusts that same action. Feedback uses the binding's settings when supplied. An explicitly disabled directional binding suppresses the generic slide binding for that direction.

Use `control --config settings.json` to load a version 1 file. Action entries accept optional `sensitivity` (positive percentage points per usable zone-axis length), `minimum`, and `maximum` (integer percentages, default 0 and 100). For example, a version 1 right zone's slide binding can contain:

```json
{"zone":"right","gesture":"slide","actions":[{"type":"volume","sensitivity":400,"minimum":10,"maximum":90}]}
```

Live control uses the first touchpad that supplies a frame. Brightness requires a built-in display with readable and writable WMI brightness. PadX matches the WMI monitor instances and picks the supported brightness level nearest to the requested target within the configured limits.

### Application profiles

The V2 file stores application profiles with their own zones and `applicationRules`, for example `[{ "processName": "editor.exe" }]`. PadX compares the foreground executable's basename case-insensitively. The first enabled profile with a matching rule wins. The default profile applies when the app is unknown, inaccessible, or still being looked up. Missing or disabled bindings in a matched profile leave the gesture inactive.

Profile selection happens at finger landing. If focus changes during a swipe, lift and start another swipe for the new app. The console prints the selected v2 profile ID when a bound slide locks. Windows can report a shared host executable for hosted windows, so several such windows may match the same rule. [Foreground detection architecture](doc/plan.md#milestone-5d--foreground-application-profiles)

The default zones cover `x = 0–0.15` and `x = 0.85–1` across the full height of the touchpad. A slide keeps its landing zone after crossing an inner boundary, subject to the existing sideways-movement limit. `control --config settings.json` can still load custom rectangles. If custom zones overlap, the first containing zone in configuration order wins.

The WPF card is topmost, click-through, and non-activating. Volume uses a blue speaker indicator and brightness uses an amber sun indicator. The reader reuses one window, combines updates that arrive before it can redraw, and positions the card relative to the primary display’s work area. Test with a second monitor and a resolution change, and confirm that typing focus and clicks through the card stay with the app underneath. The card requires a confirmed level change. Practice mode, failed writes, and updates discarded on cancellation do not show a card.

### Configuration management API

A future editor can use `IPadXConfigurationManager` in Core to read a v2 snapshot, edit a draft, validate fields by JSON path, and apply the draft for the next contact. The desktop uses the manager’s combined validate, persist, and activate operation. The separate APIs are still available for other callers. Reload reads the active store and applies a validated configuration, including a recovered backup. Import validates a chosen file for review. Export writes the current snapshot to a new file. Restore Defaults applies the built-in settings in memory.

The change event carries a complete snapshot after a successful runtime update. A WPF subscriber should dispatch its refresh to the UI thread and unsubscribe when it closes. Concurrent edits publish complete snapshots, and the touch engine keeps the settings selected at landing throughout each gesture. [API semantics and ViewModel example](doc/plan.md#milestone-5e--configuration-management-api)

### Cursor lock during slides

This test build enables cursor lock by default. After a slide crosses the normal lock threshold and its brightness or volume control opens, PadX attempts to suppress mouse movement on the current Windows desktop. This includes a physical mouse. Buttons, clicks, wheel events, and keyboard input continue to work. The reader reports whether the lock was acquired or the hook failed. The brightness or volume slide can continue if hook installation fails.

PadX releases the lock on lift, cancellation, input errors, pause, practice mode, action failure, reset, or shutdown. A missing input heartbeat releases it after 250 ms. A five-second cap releases it even if a device continues sending down frames. After either timeout, lift and start a fresh slide to acquire another lock. Press **Ctrl+C** to stop. Windows can silently remove a low-level hook, which restores movement immediately and may leave PadX without a corresponding Windows notification.

Add `"cursorLock": { "enabled": false }` at the root of a version 1 settings file and run `control --config settings.json` to disable cursor lock. With the global option enabled, add `"lockCursor": false` to an individual action entry to opt its binding out. Capture, replay, and direct level diagnostics run without a mouse hook.

On the laptop, verify the pointer still moves before the slide locks and returns on lift. During the lock, try an external mouse, its buttons and wheel, and a keyboard command. Repeat with a second finger, practice mode, and Ctrl+C during a slide. Hold a locked slide for five seconds to check the safety cap, then lift and verify a fresh slide can lock again.

### Diagnose volume or brightness without touchpad input

From the extracted Windows reader folder, run:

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
