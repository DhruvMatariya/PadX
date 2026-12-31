# Configuration compatibility for PadX 1.0.0-rc.1

The desktop opens `%APPDATA%\PadX\configuration.v2.json` under the same store lock as saves. Only when both primary and `.bak` are missing does desktop loading create validated factory V2 with a create-only write. It uses the default profile and factory edge zones, with no application profiles, startup registration or clipboard opt-in. Presets are user-created and start empty. The example JSON is never used as a seed. Standalone Reader and ordinary storage callers retain their existing missing-file behavior.

## Version policy

- V1 remains explicit through `reader\PadX.Reader.exe control --config "path-to-v1.json"`. No directory scans, automatic conversion or execution of legacy assignments occur during desktop initialization. A V1 document in the V2 slot is rejected.
- Valid V2 files load in place. Omitted optional properties use model defaults, including fullscreen pause on and Windows startup off. Existing profile IDs, application rules, binding directions, shortcuts, clipboard settings and sensitivity overrides pass through the existing V2 resolver unchanged. Local GUID-named preset envelopes remain in `Presets`. Preview and validate before applying.
- There is no schema change. Future schema numbers block loading a future primary and block overwriting a future backup. Unknown properties within V2 still fail strict validation and follow invalid-document recovery. Keep a copy before downgrading. Portable imports and local files retain their existing size and validation limits.

## Recovery

A valid primary wins. A missing or invalid primary with a valid backup is restored from the backup after preserving damaged primary bytes in a unique `.invalid-primary-*.json` archive. A damaged backup alongside a good primary is archived as `.invalid-backup-*.json` before the next successful rotation. Access errors, oversized files and unsupported versions stop replacement. If neither existing document is usable, Dashboard reports the problem and automatic Reader startup is skipped.

Exit all copies and back up the entire store before repair. Check account permissions, available space and version support. Move damaged files to a safe personal folder and restore a known valid V2 primary, or deliberately set both files aside for a fresh launch. Reopen PadX and review settings before using gestures. Keep presets and archives separate from staged files.

Desktop commits check the observed revision under the store lease. Another managed writer changing the saved revision causes a conflict. Reopen and review before reapplying edits. Each replacement uses a flushed same-directory temporary file and rename. Backup and primary replacements are separate. An interruption can leave two copies of the same valid revision. The next lease cleans recognized abandoned staging files. External writers ignoring the lock, disk failure, filesystem durability and power loss are outside these guarantees.
