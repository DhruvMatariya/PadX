# PadX 6J implementation status

Local presets, portable V2 sharing, import review, explicit replacement and Reader integration are implemented. Native WPF dialogs, physical touchpad behavior and cross-machine transfer still require Windows testing. See [6I checks](doc/windows-6i.md) for earlier hardware scenarios.

On Intel macOS the .NET 10 Release build completed with zero warnings and errors. All 463 tests passed (311 Core and 152 App). The schema and example, Reader help and synthetic replay smoke check, and Git whitespace check passed. The self-contained Windows x64 ZIP passed its integrity check and includes both executables and both .NET runtimes.

## Windows verification checklist

Use an isolated test account or copy the existing PadX configuration and backup to a safe location first. Use harmless test data.

1. Extract the full x64 ZIP into a fresh folder. Confirm PadX.App.exe and reader\PadX.Reader.exe exist. Launch PadX.App.exe. Verify the existing sidebar, Settings styles, tray, Reader status and touchpad detection.
2. Create and save an app profile, custom zone, disabled direction, explicit unassignment, shortcut and Clipboard History slide. Customize a widget and global sensitivity. Wait for Reader synchronization.
3. Open Settings → Presets & sharing → Manage presets. Use Save current as preset with a name and description. Reopen PadX, type the preset name in the list and verify its metadata. Rename it, reject a duplicate name and cancel deletion. Confirm deletion of a second disposable preset.
4. Export configuration to a new local .padx file. Attempt the same filename again and verify the first file survives. Inspect the JSON for profiles, action operations, widgets and shortcuts. Check that no preset description, runtime logs or clipboard text appear.
5. Transfer the file to another Windows account or computer with the same PadX build. Import, review the counts and assignments, cancel, and verify its existing configuration is unchanged. Repeat and decline the final confirmation.
6. Try copies with malformed JSON, an unknown property, schemaVersion 3, duplicate zone IDs, an invalid executable path, an unsupported action and more than 4 MiB of content. Check each reports an error without changing settings or triggering a shortcut.
7. Import the valid file, confirm Apply and save, verify synchronization and restart PadX. Compare settings and app-specific gestures. Check the shortcut only fires on its assigned gesture. Check clipboard history remains local.
8. Review the saved preset, apply a different layout while a slide is active, and verify that only the next contact uses the new assignment. Stop Reader, apply again and verify Reader loads the saved settings at startup.
9. Review factory defaults. Cancel first, then confirm in the test account. Verify the default layout and removal of app profiles. Restore the saved preset. Check the previous valid configuration in the .bak file.
10. Check dialogs at minimum window size and high scaling, keyboard traversal, dropdown search, confirmation focus, error wrapping and scrolling. Confirm existing brightness, volume, cursor locking, fullscreen pause and diagnostics still work.
