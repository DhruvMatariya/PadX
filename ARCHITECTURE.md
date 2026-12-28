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
