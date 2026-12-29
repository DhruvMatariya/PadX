# PadX engineering decisions

## 6J · Portable configuration and local presets

- Use the existing V2 JSON format for .padx. A third-party recipient needs only the matching PadX version. Strict rejection of unknown fields prevents accidental loss on round trips. V1 remains a separate Reader option.
- Keep user-entered names, descriptions, creation timestamps and preset revisions in local files. Use generated identifiers for storage and case-insensitive unique names for display. This separates personal library metadata from shared settings.
- Require explicit review and confirmation for full replacement, including factory defaults. Preserve existing destinations on export. The same validated snapshot appears in review and goes to the conditional save.
- Keep the existing Settings navigation, modal design and automatic save behavior. A replacement updates every editor through the shared configuration manager.
- Treat files as untrusted plain text. Only V2 data is decoded. Sharing never loads programs, accesses clipboard history or resolves an executable from an imported path. User-defined labels and shortcuts are visible to recipients. Users should review them before sharing.

## 6K · Background ownership and sign-in

- Reuse the bundled Forms NotifyIcon and PadX.ico for one menu and the existing level flyout. Retain the entry point even when routine status is hidden. No extra tray dependency is required.
- Prefer one named HKCU Run value for an unpackaged executable. It supports quoted arguments and readback without creating a Startup folder shortcut or managing shortcut targets. Only explicit Settings changes and repairs write it. A future uninstaller should remove the current user's PadX value after verifying it belongs to the installation being removed. Never remove the Run key or another installation's entry.
- Check desktop ownership before loading configuration so duplicate launches cannot race store recovery. A scoped event accepts activation only. Stop recovery on shutdown and keep manual pause in memory for this session. The existing applied V2 snapshot remains authoritative for practice.
