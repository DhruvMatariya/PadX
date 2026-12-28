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
- System.Text.Json for versioned settings. The version 2 store uses `%APPDATA%\PadX` on Windows.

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

### Milestone 5A — Profile-based configuration

The live reader still accepts the version 1 `AppConfig` format above through `control --config`. Milestone 5A introduces a separate version 2 domain for review. See the [JSON Schema](padx-configuration-v2.schema.json) and the [complete example](padx-configuration-v2.example.json), which gives the left brightness action a sensitivity of 400 and the right volume action a sensitivity of 550 with feedback enabled.

```mermaid
flowchart TD
    Config[PadXConfiguration] --> Global[GlobalSettings]
    Config --> Fallback[Default ProfileConfiguration]
    Config --> Apps[Application ProfileConfiguration list]
    Apps --> Rules[ApplicationMatchRule list]
    Fallback --> Zones[ZoneConfiguration list]
    Apps --> Zones
    Zones --> Geometry[Zone geometry and ID]
    Zones --> Bindings[GestureBinding list]
    Bindings --> Action[ActionConfig and stable action ID]
    Bindings --> Override[Optional FeedbackConfiguration]
    Global --> Feedback[Default FeedbackConfiguration]
```

The default profile must be enabled and unconditional. Each application profile has an ID, an enabled flag, and at least one exact executable basename rule such as `editor.exe`. Rules describe alternatives and compare case-insensitively. Version 2 profiles own their zone lists. The default profile is the fallback when no application profile applies.

Zones use normalized coordinates with `(0, 0)` at the top left and `(1, 1)` at the bottom right. Width and height are positive normalized lengths. Edges are inclusive. When enabled zones overlap or share an edge, the first containing zone in configuration order wins. A directional binding takes precedence over the `none` binding for the same gesture. Slides may use `none` for either direction. Other gestures require `none`. A directional slide must follow the zone's long axis, with square zones treated as horizontal.

Sensitivity is resolved separately for each action in this order:

1. The binding's `action.sensitivity`.
2. The zone's default for that action.
3. The profile's default for that action.
4. The global default for that action.
5. The built-in default of 500 percentage points per usable zone-axis length.

An omitted or null override inherits. Sensitivity uses the same units as the live version 1 reader. Action settings reuse the existing typed `ActionConfig` for `brightness` and `volume`. Minimum and maximum percentages default to 0 and 100, and `lockCursor` is an optional binding override. Future actions will add stable IDs and explicit typed settings or validation rules.

Global feedback defaults to enabled for 1200 ms at the bottom center in the dark theme. A binding may replace the entire feedback configuration. Omitted fields in a replacement use the feedback model defaults. The supported duration is 100–10000 ms. Optional width and height are 120–1024 and 48–512 device-independent units. When omitted, size is left to the presenter.

`ConfigurationJson.Options` defines strict JSON member and type handling. The JSON Schema checks document shape and field ranges. `ConfigurationValidator.Validate` reports semantic errors with JSON-style property paths, including duplicate IDs, out-of-bounds rectangles, conflicting bindings, inverted limits, and invalid rules. It collects errors without modifying the document. Profile IDs are unique across the document, zone IDs are unique within their profile, and both comparisons are case-insensitive.

Version 2 uses `schemaVersion` to distinguish it from the live version 1 `version` field. Unsupported versions are rejected before semantic validation. A later migration can explicitly map version 1 global zones and profile bindings to versioned profile documents while preserving numeric sensitivity, action IDs, and `w`/`h` geometry. The versioned contract can also be used for later preset import and export.

### Milestone 5B — Configuration persistence

`ConfigurationService` accepts an `IConfigurationStorage`. The default file store resolves the current user's application data directory using .NET and uses `%APPDATA%\PadX\configuration.v2.json` on Windows. Tests and other callers can supply a directory explicitly. The store creates its directory when it needs to, and writes UTF-8 JSON matching the [version 2 schema](padx-configuration-v2.schema.json).

Managed load, save, and recovery operations acquire an exclusive lock file in the store directory. A save validates a complete serialized snapshot, then stages writes into uniquely named temporary files beside their destinations. Each temporary file is flushed to disk and closed before it is moved over the destination. When a valid primary exists, its original bytes become `configuration.v2.json.bak` before the new primary is committed. The first save creates the primary. A later save creates the first backup. The store attempts to remove interrupted staging files it recognizes while it holds the lock. The lock file stays in place so all cooperating instances use the same lock identity.

`LoadAsync` reports missing settings on a fresh store. When the primary is missing or invalid, it validates the backup before restoring it, and keeps an exact archived copy of any damaged primary. Recovery returns a distinct status and file diagnostics. When neither document is usable, `InitializeDefaultAsync` is the explicit recovery operation. It archives damaged originals first, then creates defaults. `CreateDefault` only creates a model. A readable but unsupported schema, including legacy v1, returns a version error and is protected from automatic recovery or replacement.

`ImportAsync` reads and validates a v2 file for review. A separate save applies it to the store. `ExportAsync` creates a new portable JSON file at a separate path and preserves existing files. Load, save, import, and export return statuses with file and JSON-path diagnostics. Cancellation propagates until a write reaches its rename; once that rename completes, the write is committed.

The backup and primary are separate atomic replacements, so an interruption can leave the backup holding the same valid revision as the primary. Durability depends on same-directory rename, flush and lock support on the filesystem. Directory metadata is not flushed separately. The lock coordinates cooperating PadX processes, so external editors should avoid modifying the files during a write. Cleanup of interrupted exports is limited to the active export operation because export folders are user-selected.

The explicit `control --config` path continues to use its version 1 format. A future migration can read v1 explicitly, preserve sensitivity and geometry, validate the converted v2 document, and save it separately while retaining the original.

### Milestone 5C — Configuration-driven gesture execution

The live Windows reader calls the configuration service at startup. It activates a validated primary or recovered backup. If the store is missing, corrupt, inaccessible, or unsupported, it reports the result and runs the default edge profile in memory. Startup leaves existing files in place except when the store can recover a validated backup. Version 1 files still use `control --config <file>`. There is no automatic migration.

The engine uses the v2 default profile's enabled zones in configuration order. The recognizer chooses the zone on landing and keeps it for the contact. Once a slide locks, the resolver matches the initial direction in that zone. A disabled exact match suppresses the generic binding for that direction. A direction reversal feeds a signed delta to the same action. `ApplyConfiguration` queues a validated replacement for the next contact, including its geometry, bindings, and cursor-lock policy. File changes take effect on restart in the reader. `startInPracticeMode` applies at startup, and `--practice` can also enable practice mode for that run.

Windows registers brightness and volume in the level-action registry using stable IDs and explicit device factories. The registry validates typed parameters and can accept a registration-specific validation function. A future level action can add its registration and schema support without changing the recognizer. The action worker retains its existing coalescing, cancellation, and cursor-lock safeguards. It reports verified hardware changes to the overlay with the resolved feedback settings. The overlay uses the configured visibility, duration, placement, size, and theme.

Milestone 5C introduced configuration-driven brightness and volume slides. Other gestures remain available from the recognizer for future actions.

### Milestone 5D — Foreground application profiles

The v2 reader starts a Windows foreground monitor when at least one application profile is enabled. A dedicated message thread subscribes to foreground-window changes and updates a cached executable basename using the window owner's process ID. The touch path checks the cached window and process identity at landing. A missing or mismatched cache entry requests a background refresh and uses the default profile for that contact. Process-image queries run off the input path, and the monitor unsubscribes on shutdown.

Core selects the first enabled application profile in configuration order with any exact, case-insensitive `applicationRules[].processName` match. It uses the default profile when there is no match or the foreground process cannot be confirmed. A matched profile supplies its complete zone and binding layout. A missing or disabled zone or binding leaves that gesture inactive. This v2 rule is separate from the legacy v1 configuration path.

The recognizer requests the selected profile's zone list when a contact lands. The engine retains that configuration and profile through the gesture, including its initial slide direction, resolved action, sensitivity, feedback, and cursor-lock policy. A foreground switch applies on the next landing. Rapid focus changes can briefly use the default while Windows delivers an event and the executable lookup completes. Protected or inaccessible processes and desktops may also use the default. For hosted windows the identity is the owning executable, which can be shared by several applications.

### Milestone 5E — Configuration management API

`IPadXConfigurationManager` is the Core contract for a future editor. The application host creates one `PadXConfigurationManager` with the existing `ConfigurationService` and its live v2 `PadXEngine`. The host should provide foreground detection for that engine even if there are initially zero application profiles, so profiles added later can match. Runtime changes made through the manager raise its event. The console reader keeps its existing startup and v1 command-line paths.

| Operation | Effect |
| --- | --- |
| `GetCurrent` | Returns the immutable v2 snapshot for the next contact. Use record `with` expressions and replacement collections to edit any supported setting in a draft. |
| `Validate` | Returns validation errors with JSON paths for field-level reporting. |
| `Apply` | Validates and atomically publishes the draft in memory. Invalid drafts keep the previously applied configuration. |
| `SaveAsync` | Persists the snapshot taken when the save enters its store operation. Uses the existing atomic write and backup policy. |
| `ReloadAsync` | Loads the active store, including validated backup recovery, and applies it. If a newer runtime edit arrives during reload, the result reports a conflict and keeps that edit. |
| `ImportAsync` | Reads and validates a selected v2 file for review. The editor can apply the returned draft and save it in separate steps. |
| `ExportAsync` | Writes the current snapshot and schema version to a new file. Existing destination files are preserved. |
| `RestoreDefaults` | Applies built-in defaults in memory. A separate save follows the normal store rules. Repairing a damaged store without a valid backup still uses the explicit storage initialization operation described in 5B. |

Apply, reload, and persistence operations return `ConfigurationResult`. Show its status and diagnostics to the user. Each diagnostic has a JSON path, message, and a file path when relevant. An unsuccessful save leaves the applied settings active in memory so the user can review the error and retry. Unsupported schema versions and malformed documents are rejected through the existing v2 parser.

Save and reload share an asynchronous store gate. File I/O runs outside the engine lock, so touch processing and in-memory edits can continue during slow storage operations. The engine publishes each prepared configuration under its existing lock. Contacts that have already landed keep their configuration, profile, zone, binding, sensitivity, feedback, and cursor-lock policy. The next contact uses the latest published configuration. Keep proposed draft collections stable until `Apply` returns.

`ConfigurationChanged` fires after a successful apply, reload, or restore. It carries the applied snapshot and runs outside the engine and store locks. Subscribers can remove themselves with `-=`. Callbacks may run off the UI thread, and concurrent publishers may deliver events out of order. Dispatch a refresh to the UI thread and read `GetCurrent` there to show the latest revision.

A ViewModel can stage a full draft, apply it, and then save if the user requested persistence.

```csharp
var current = manager.GetCurrent();
var draft = current with { Global = current.Global with { CursorLock = new(false) } };
var applied = manager.Apply(draft);
if (applied.Status == ConfigurationStatus.Success && userRequestedSave)
{
    var saved = await manager.SaveAsync(cancellationToken);
    ShowDiagnostics(saved.Diagnostics);
}
else
{
    ShowDiagnostics(applied.Diagnostics);
}
```

### Milestone 6A — WPF application shell

`PadX.App` keeps presentation in `Views`, observable state in `ViewModels`, application composition and the UI dispatcher in `Services`, sidebar selection in `Navigation`, and shared styles and page templates in `Resources`. The dashboard uses CommunityToolkit.Mvvm. WPF code-behind initializes views, and the application entry point owns startup and shutdown. Core remains platform-independent.

WPF owns the process lifetime. The application builds a Microsoft DI container on its Dispatcher thread and creates one window, one instance of each page ViewModel, one action runner, one V2 engine, and one `IPadXConfigurationManager` for the process. The `IPadXEngine` registration resolves the same engine instance. The container disposes the manager's dashboard subscriber and asynchronously shuts down the runner after the application stops its engine. Constructor dependencies keep the ViewModels independent of service resolution. [Microsoft DI lifetime guidelines](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection/guidelines)

The sidebar binds its selection to `ShellNavigation.Selected`. WPF data templates map the selected ViewModel to its view. Page ViewModels retain their state when switching destinations. Standard list selection supports Tab and arrow keys. To extend the shell, register a page's ViewModel in `DesktopServices`, add its destination to `ShellNavigation`, and map its view in `PageTemplates.xaml`. Use the shared design resources for new controls.

Startup subscribes to configuration changes before calling `ReloadAsync` through `IPadXConfigurationManager`. The reload runs off the UI thread. The dashboard dispatches presentation updates back to WPF and reads `GetCurrent` at refresh time so an older queued event cannot overwrite a newer snapshot. It reports loaded, recovered, missing, and failed store states. Missing or unreadable configuration leaves the engine's current snapshot available. Dashboard counts describe that snapshot and include disabled profiles and zones. Closing cancels startup work and removes the subscription. [WPF Dispatcher threading model](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model)

The shell has a read-only dashboard and four placeholder pages. For future configuration editing, inject `IPadXConfigurationManager` and use the draft, validation, apply, and save flow in 5E. Touch input is disconnected in the desktop process, and the console reader still owns capture, foreground detection, and live gesture actions. The app's Windows target provides WPF and is used for publishing. Its portable target compiles the same ViewModels and navigation for tests on macOS and Windows.

### Milestone 6B — Dashboard and touchpad preview

The Dashboard keeps the startup and refresh flow from 6A. It projects the current `IPadXConfigurationManager` snapshot into counts and refreshes the preview on the Dispatcher. Counts cover the default profile and all configured application profiles. The enabled-zone count reflects each zone's enabled flag, including zones in disabled application profiles. Configured bindings include disabled entries. The touchpad input status describes the desktop process. Live capture belongs to `PadX.Reader`.

`TouchpadPreviewViewModel` accepts a profile and exposes presentation data for its zones and bindings. The Dashboard supplies the default profile. The reusable `TouchpadPreview` WPF control draws the regions and shares its selection with the keyboard-accessible zone picker. A refreshed snapshot keeps the selected zone by profile and zone ID when it still exists. The details show the configured normalized geometry, enabled state, gestures, directions, and action names from existing binding IDs. An empty or unavailable default profile shows a link to the Zone Editor placeholder.

The preview fits a 3:2 surface into the available space, up to 480 WPF device-independent units wide. V2 stores normalized geometry with its origin at the top left. The layout panel multiplies `X` and `Width` by the fitted width and `Y` and `Height` by its height. This preserves each region's relative bounds as the window resizes. The 3:2 ratio describes the preview surface. The configuration contains normalized geometry and carries no physical touchpad aspect ratio. Small regions expose their names in tooltips and remain available through the picker, including when regions overlap.

Selection is read-only. This milestone defers creating, dragging, resizing, deleting, and saving zones to the Zone Editor work in 6C. Binding editing and application profile management are outside this preview.

### Milestone 6C — Zone Editor

The Zone Editor creates an isolated default-profile draft from the snapshot returned by `IPadXConfigurationManager`. Each draft item keeps its zone ID, binding list, and other untouched fields. Draft changes replace only the default profile's zone list and preserve its order. The editor and the read-only Dashboard share the same `TouchpadPreview` and normalized layout panel. Only the editor enables pointer capture and resize handles. Zone selection is shared between the map and the list.

Pointer movement converts device-independent deltas to normalized deltas by dividing each axis by the fitted preview dimension. Dragging preserves width and height, and resizing anchors the opposite edges. Both clamp to the surface. The minimum new dimension is 0.02 of the corresponding axis. A smaller zone loaded from an existing file can keep that dimension. Esc, window deactivation, lost capture, or navigation away cancel the interaction. Numeric validation uses the same geometry rules and keeps unparseable or out-of-bounds text in the draft while the map shows its last valid rectangle. Full V2 validation remains in the configuration manager. The editor stops moves and resizes at neighboring boundaries. Existing overlaps from saved files keep their original list priority and can be separated in the editor.

Adding a zone searches for a clear placement, first using the preferred 0.20 by 0.20 size, then trying narrower or shorter rectangles down to the editing minimum. If no region fits, the editor leaves the draft unchanged and asks the user to make space. Deleting asks for confirmation and removes only the selected draft zone.

`ApplyIfCurrent` compares the draft's baseline snapshot atomically before applying a validated replacement. An external update leaves a dirty draft intact and blocks Apply until Reset reloads the latest snapshot. `SaveIfCurrentAsync` checks that the editor's applied snapshot is still current when the save begins, then uses the existing file store and backup policy. Draft edits never enter the save. A failed apply or save keeps the draft and reports the error.

### Milestone 6D — Gestures, actions, and desktop Reader

The Gestures & Actions page uses the default profile and reuses the read-only touchpad preview for zone selection. Its draft contains a row for each recognized gesture, the either-direction slide fallback, and the four directional slides. The editor displays which directions fit the zone's long axis. An exact disabled binding suppresses fallback. Removing an exact binding allows the fallback again. The current level action runner executes slides, so configured tap, double-tap, and hold rows are identified as recognition-only for now.

The action selector enumerates the existing level-action registry. Volume and Brightness expose the existing V2 sensitivity, level limits, feedback settings, and cursor-lock override. The sensitivity display and runtime resolver use the same precedence resolver, which checks the binding, zone, profile, global settings, and then the built-in default. The editor uses the snapshot-checked Apply and Save from 6C and keeps its draft when a newer runtime revision arrives.

Windows build and publish stage Reader under `reader/PadX.Reader.exe` relative to `PadX.App.exe`. A self-contained desktop publish also self-contains the Reader and its Windows dependencies. The desktop process manager serializes launch, stop, and restart and owns only the child it starts. Reader control uses a per-user temporary file lease keyed by Windows session, so a current standalone `control` instance and the desktop child cannot both control gestures in the same session.

The internal `desktop-control-v1` child mode uses redirected standard streams. Reader emits `PADX-READER/1 READY` after Raw Input registration and device enumeration. The desktop waits for that signal or exit, with a 15-second startup deadline. Readiness reports registration, while touchpad compatibility and gesture detection require hardware verification. Stderr supplies diagnostics and unexpected exits report their exit code. Restart is explicit and has no automatic retry loop.

On stop, restart, or desktop exit, closing the child's input requests normal cancellation. The child also observes EOF if the desktop terminates. Stop waits up to five seconds before escalating to termination of the owned child and waits again for exit. Standalone `capture`, `replay`, `level`, and `control --config` retain their CLI. Apply affects the desktop engine, while Reader loads saved V2 settings at startup and on restart. The desktop sends lifecycle signals over the private channel and continues to use the configuration manager for persistence.

#### Milestone 6D.1 — Configuration usability

Reset Draft reloads the latest applied snapshot. Restore Default Zones stages the canonical factory layout for the default profile. It retains compatible bindings and sensitivity on matching draft or applied zone IDs. A missing factory zone returns with its built-in bindings. The confirmation identifies custom zones and incompatible directional bindings that would be removed. Global settings and other profiles stay in the draft's original snapshot. Apply and Save keep the version checks from 6C.

Gestures & Actions separates zone selection, gesture choice, and action details. Available slide directions use the same axis check as V2 validation. Directional rows show whether they use the shared slide action. Configured taps and holds are stored without live level controls, and slide-only settings are hidden for those rows. Restore Default Assignments changes only the selected zone's draft. After a save in either editor, a shared desktop notice remains until Reader successfully starts or restarts against that saved revision.

### Milestone 6E — Gesture reliability and global settings

V2 distinguishes a missing directional override, a disabled assignment, and a deliberately unassigned direction. The last case serializes as a disabled binding with action type `none`. The resolver stops at that exact binding, so the shared slide cannot run. Existing V2 files remain valid. Older binaries cannot read the new marker or non-default launch properties, so the desktop and Reader should be updated together. Startup options are omitted from serialized configurations when they have their built-in values.

Global Settings uses the same snapshot-checked Apply and Save as the other editors. Its factory restore changes only `global`. Reader reports a fingerprint of the validated V2 snapshot it loaded, and the desktop compares it to the saved revision before clearing the restart notice. A bundled Reader with an unusable saved store reports failure, preserving the distinction between a missing file on first launch and a failed load of user settings.

Fullscreen sampling runs off the Raw Input loop. It checks visible bounds of the current foreground window against its monitor, excludes the desktop and maximized captioned windows, and samples same-window mode changes. Detection is geometric, so an application whose visible window covers its monitor may be treated as fullscreen. The engine latches suppression at contact boundaries. A slide already in progress can complete and releases its cursor lease normally. New contacts in fullscreen are ignored until lift, including when fullscreen ends while a suppressed contact is down.

### Live Reader configuration synchronization

All desktop configuration editors use one serialized apply service. The manager verifies the baseline, validates and atomically saves the draft using the existing backup policy, and then activates the saved snapshot on the desktop. Reader receives a versioned reload request with a correlation ID and the saved configuration fingerprint over the owned child's standard input. Reader validates the primary file independently, compares its fingerprint, installs the snapshot for new contacts, and replies on standard output. The request avoids both periodic file polling and shipping a separate copy that could diverge from the file. A live reload never recovers a different backup revision in place of the requested primary.

Raw Input only sees the engine's existing snapshot publication. File I/O, validation and acknowledgement run independently of input. Contacts already down retain their prior assignment and practice setting. A timeout, negative acknowledgement, or lost Reader leaves the saved desktop configuration in place. While Reader is running, PadX retries the saved revision in the background with exponential backoff capped at 30 seconds. A newer save supersedes pending retries. The desktop-owned Reader continues to use EOF for shutdown, and the session lease prevents concurrent control. A standalone Reader is outside the desktop's channel and loads saved state on its next launch.

Gestures & Actions keeps Reset Draft for unapplied work. Reset Selected Gesture commits only that assignment: use the original shared factory action when the shared assignment still matches, or restore the factory action as an exact override when it has changed. Other drafts, bindings, and settings stay in their respective scopes.

### Milestone 6F — Application Profile Manager

The desktop profile manager edits the V2 `ApplicationProfiles` collection. It keeps the protected fallback in the list for context and leaves the fallback data in the original snapshot. Profiles get stable IDs at creation and copy the applied fallback's zones and bindings as their starting layout. Rename, enable and executable rule edits remain drafts until Apply, Save & Sync. Confirmed deletion of a saved profile commits only its removal against the current snapshot, publishes the change to all selectors and syncs Reader. Other profile drafts are preserved. The full configuration uses the same validation, backup, and revision acknowledgement as the other editors. Import and export continue to use the V2 representation.

The manager uses Core's executable basename validation and prevents adding duplicate rules anywhere in the draft. Existing files with duplicate rules across profiles remain valid, and the manager shows the winner using the first-enabled resolver. Matching uses the foreground executable, so browser tabs share a profile. Foreground resolution continues at contact landing, and an existing contact keeps its original profile and binding during a live update.

Zone Editor and Gestures & Actions share a profile picker keyed by stable ID. Each drafts and replaces only the chosen profile's zones or assignments, using that profile's sensitivity in the gesture editor. Disabled application profiles remain editable. The shell follows the last selected saved profile between clean editors and preserves any unapplied draft on navigation. Explicit profile changes ask before discarding a dirty draft, and an external update blocks stale commits. If an applied profile disappears, the next clean load selects the fallback. Dashboard's preview always shows the fallback.

Zone Editor offers Load Active Layout when the draft conflicts and keeps Restore Default Zones scoped to the selected profile. Gestures & Actions shows synchronization status. Dashboard contains Reader diagnostics. Manual Reader restart remains on Dashboard.

### Milestone 6G — Application discovery and directional operations

The application picker gathers user and common Start Menu shortcuts, App Paths and executable DisplayIcon registrations in user and machine registry views. Discovery runs on demand off the UI thread. The catalog merges identical normalized paths case-insensitively and uses shortcut names, registration names or file metadata and available icons for display. Browse checks a local Windows executable. Profiles save only the executable basename, so two installations with the same basename share foreground matching. Packaged applications and launchers may lack a usable target.

V2 directional volume and brightness slide bindings accept an optional `operation` of `increase` or `decrease`. Omission retains Left/Up increase and Right/Down decrease. Shared bindings omit the field. The resolver fixes the multiplier when the slide locks. The runner applies it once to signed movement before scaling and coalescing. Reversals stay on the locked action. Live updates use the same full snapshot and acknowledgement channel. Older strict Readers reject the added field, so distribute the bundled pair together.

### Milestone 6H — Application identity and live diagnostics

The desktop asynchronously enumerates Shell AppsFolder alongside the classic sources. A packaged entry uses the family and application ID from Windows, deduplicated case-insensitively. V2 rules contain either `processName` or `applicationId`. Older executable-only documents remain valid. Older strict binaries cannot interpret the added field. The foreground worker queries the process application user model ID and image basename together and publishes a single cache entry after verifying the foreground window. The first enabled profile matching either identity wins. An inaccessible identity falls back to the remaining available information. Hosted apps may be unidentifiable. Shell icons and target paths are best effort.

The new page observes the existing managed Reader via a unique current-user duplex named pipe passed to the child at launch. The configuration and shutdown streams remain independent. The input callback replaces a single sample and records transitions in a 32-entry drop-oldest buffer. A worker maps the latest sample against its captured profile, serializes at most about 30 packets per second and waits for the desktop response. The desktop awaits a Dispatcher update before replying, rejects old timestamps and sessions, and retains 50 recent events and 12 positions per finger. A stale sample clears indicators. Transient positions may be skipped. No contact history is saved to disk.

The response requests live or preview behavior. Reader latches preview alongside practice mode at the next contact boundary and confirms readiness separately. A held contact finishes under the original policy. Closing the diagnostic channel releases the request. The prediction controls read the applied V2 snapshot and have no action runner. The desktop setup marker lives under local application data, separately from configuration and recovery. The directional editor hides legacy shared rows while retaining their fallback, disabled and explicit suppression semantics.

[Implementation status and Windows checklist](windows-6h.md)

### Milestone 6I — Profile synchronization, tap shortcuts and Clipboard History

The configuration manager remains authoritative. On applied changes and navigation the editors read its latest snapshot, refreshing picker options separately from their edit baseline. Binding during list replacement cannot initiate a profile switch. Clean views reload by stable ID. Conflicting drafts block saves until a confirmed switch or reload. The desktop and Reader use the existing revision acknowledgement for V2, including the new optional settings. Update the pair together.

The recognizer pairs taps using the first landing’s projected profile and enabled bindings. A keyboardShortcut action stores a key and optional plus-separated modifiers. A pending shortcut has one timer for the existing double-tap interval. Under the engine lock either the next frame or the timer consumes that pending event. Cancellation, pause and shutdown invalidate pending work. Confirmed shortcuts run on the same serialized worker as level actions. Reader checks held keys, uses SendInput and releases injected keys in reverse order on partial failure. OS-reserved shortcuts and elevated processes may prevent delivery.

The clipboardHistory action supports directional slides along either zone axis, gated by global.clipboardHistoryEnabled. Initial lock opens the session and consumes the lock displacement. The optional V2 operation maps increase to Next item and decrease to Previous item. Left and up default to previous, right and down to next. Each signed X delta in a horizontal zone or Y delta in a vertical zone, including the release sample, contributes delta / usable axis length × sensitivity rows with polarity fixed at lock. Reader coalesces updates by sending the running offset. Desktop starts at the middle row (upper middle for even counts), adds changes in offset to a fractional index, clamps to the list and rounds to the nearest row. Reversal stays in the same session. Only COMMIT selects an item. Cancellation closes the session pipe.

The WPF target uses Windows SDK projections for build 19041. The [history API](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.datatransfer.clipboard.gethistoryitemsasync) was introduced in Windows 10 version 1809. The desktop targets version 2004 and later. The [Clipboard class documentation](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.datatransfer.clipboard) describes UI-thread and focus requirements. The STA WPF Dispatcher runs IsHistoryEnabled, GetHistoryItemsAsync, preview extraction and SetHistoryItemAsContent with the original history item. The click-through overlay does not request focus. Windows may deny access from the background. The service surfaces disabled, denied, empty, deleted, unsupported and failed outcomes without trying to activate the app.

Each managed Reader gets a unique current-user pipe. Only OPEN, MOVE, COMMIT, numeric offsets and status replies travel on it. The existing diagnostics pipe remains separate. Preview strings are limited to 72 characters plus ellipsis. Selection disposal and overlay cleanup drop native references and preview rows, including after disconnection. PadX does not subscribe to clipboard changes or persist clipboard data. Standalone Reader has no clipboard host.

[Implementation status and Windows checklist](windows-6i.md)

### Milestone 6J — Presets and sharing

Settings opens a modal review session after flushing its own pending edits. Other editors retain their draft conflict behavior. A preset stores the entire applied V2 object with local metadata in a generated file under `%APPDATA%\PadX\Presets`. The application locks the library for changes and checks the selected preset revision before rename, delete or preview. A damaged entry cannot replace the active configuration.

The portable file is the [V2 example](padx-configuration-v2.example.json) format, saved as UTF-8 JSON with extension `.padx`. No wrapper, storage paths, preset metadata, clipboard data or live process state are added. Export validates a snapshot and atomically creates a new file. Import loads a proposed document with the existing strict parser and domain validator. The [schema](padx-configuration-v2.schema.json) describes the document. Runtime checks also enforce unique IDs, executable basenames, supported app IDs, in-bounds rectangles, valid operations, action settings and zone axes. Rules and assignments are nested, with no external files to resolve.

Shared documents have a 4 MiB limit, at most 20 nesting levels below the root, 100,000 JSON values, 256 application profiles, 256 rules and zones per profile, eight bindings per zone and 512 UTF-16 units per string. Sharing rejects duplicate keys, unknown fields, malformed collections, control characters, directional overrides in text and obvious machine paths in labels. Only V2 is accepted. Supported older V2 files use existing defaults for omitted optional fields. No automatic V1 or future-version conversion occurs. Existing local Reader loading keeps its own compatibility rules.

Review pins the candidate and original applied snapshot. The confirmed replacement uses the existing conditional save and activation pipeline. An observed disk revision is checked under the file lock before rotating the backup. The Reader receives the resulting revision through its normal reload channel. Startup settings apply next launch. See [architecture](../ARCHITECTURE.md) and [Windows checks](../IMPLEMENTATION_STATUS.md).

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
