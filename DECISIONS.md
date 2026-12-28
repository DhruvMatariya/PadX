# PadX engineering decisions

## 6J · Portable configuration and local presets

- Use the existing V2 JSON format for .padx. A third-party recipient needs only the matching PadX version. Strict rejection of unknown fields prevents accidental loss on round trips. V1 remains a separate Reader option.
- Keep user-entered names, descriptions, creation timestamps and preset revisions in local files. Use generated identifiers for storage and case-insensitive unique names for display. This separates personal library metadata from shared settings.
- Require explicit review and confirmation for full replacement, including factory defaults. Preserve existing destinations on export. The same validated snapshot appears in review and goes to the conditional save.
- Keep the existing Settings navigation, modal design and automatic save behavior. A replacement updates every editor through the shared configuration manager.
- Treat files as untrusted plain text. Only V2 data is decoded. Sharing never loads programs, accesses clipboard history or resolves an executable from an imported path. User-defined labels and shortcuts are visible to recipients. Users should review them before sharing.
