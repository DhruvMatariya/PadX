# PadX architecture

The [project plan](doc/plan.md) covers input, recognition, action execution, profiles, persistence and the WPF shell. This note describes the configuration sharing boundary introduced in 6J.

## Desktop workflow

Settings opens SharingDialog with a fresh SharingViewModel. The window supplies native open/save pickers and the existing confirmation dialog through ISharingDialogs. The session uses the desktop’s singleton manager, ConfigurationApplication and PresetStore. The view model separates browsing from reviewing, and serializes interaction while file work is in progress.

PresetStore uses FileConfigurationStorage in a separate Presets directory. Each GUID-named file contains metadata and a complete V2 payload. Names never become paths. Each operation checks the library lock. A revision guards against stale name changes and removals. Metadata can be listed without activating or executing any configuration. The V2 parser checks the payload on review and before writing.

## Replacement boundary

1. Export snapshots the manager’s applied state. Import and preset review validate without invoking the engine. The review keeps the parsed proposal so replacing a selected file cannot change what gets applied.
2. On confirmation, ConfigurationApplication calls ApplyAndSaveIfCurrentAsync. The manager checks the original snapshot and the last observed store revision. The persistence service validates, preserves the previous valid file and replaces the primary atomically.
3. After a successful write, the manager activates the persisted snapshot and notifies subscribers. Reader receives the revision and independently validates the saved document. Failed live synchronization is reported separately from a failed save. Existing retry behavior remains in effect.
4. New contacts use the acknowledged snapshot. A contact in progress retains its landing context. No preset-specific recognizer, action executor or input listener exists.

The separate manager methods Apply and SaveAsync remain available for memory-only activation and explicit persistence. The desktop uses the combined operation so a failed write cannot activate the proposed configuration.

## 6K · Background desktop session

- App acquires DesktopInstance on the WPF thread before building the desktop service provider. A current-user, current-session mutex controls ownership. A named auto-reset event in the same scope buffers activation until the singleton MainWindow is ready. Only activation crosses this boundary. Reader retains its own independent session lease.
- After Dashboard loads configuration, DesktopSession connects the existing NotifyIcon and ReaderControlsViewModel. WPF uses explicit shutdown. Minimize and the default X path hide MainWindow. Hiding ends cursor confinement in Test Touchpad. The touch diagnostic pipe acknowledges hidden mode with byte 2, drops presentation work and slows to a 500 ms heartbeat. Gesture processing remains in Reader.
- ReaderProcessManager serializes launches, reloads, pause commands and retries. READY follows registration. SETPAUSE carries a request GUID over redirected stdin. MODES echoes the GUID, practice preference and effective pause reason. Spontaneous updates use an empty GUID. Practice follows the existing saved revision and contact snapshot. Manual pause reaches a replacement Reader via --paused before registration.
- Unexpected exit disposes the child and its diagnostic and clipboard pipes. The manager reports failure, schedules cancellable retries outside the operation semaphore and checks the live recovery preference before each launch. Three retries use 1, 2 and 4 seconds. A minute of continuous readiness restores the budget on the next exit. Deliberate stops, initial launch failures and manual restart failures do not trigger retries.
- StartupRegistration checks the quoted Environment.ProcessPath plus --startup against the current user's Run value. Settings persists consent before writing and verifying registration off the dispatcher. A discrepancy offers explicit repair. V2 adds optional startWithWindows, exitOnClose, disableReaderRecovery and hideTrayStatus flags, all false when absent. The separate Reader auto-start and minimized-launch options still apply.
- Explicit exit and Windows SessionEnding cancel pending Reader work immediately. Manager disposal shares the same shutdown task. Stdin EOF lets Reader release hooks and native resources. The manager retains its timeout and owned-child kill fallback. Normal exit flushes Settings. OnExit bounds its fallback wait to three seconds, releases the activation wait and mutex on the owning thread and lets Windows close remaining handles. Forced termination can interrupt saves.
