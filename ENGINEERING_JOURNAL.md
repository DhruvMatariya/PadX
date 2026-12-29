# Engineering journal

## 2026-12-28 · Milestone 6J

The checkout initially preceded the contributor’s UI merge. Fast-forwarded to the existing merged revision f83d7fb and verified the redesigned baseline of 431 passing tests. The Settings page now auto-saves and includes widget placement, appearance and clipboard controls. The sharing workflow reuses that page and its dialog style.

Extended the existing V2 persistence service with bounded portable reads. Reader reload uses the local document path so sharing limits do not change existing live configuration support. The library stores complete snapshots including widget settings. Reviews retain the exact file contents as validated configuration objects.

Tested cancellation, source replacement after review, unrelated configuration changes, a competing store writer, backup recovery, active versus subsequent contacts and shared WPF control styles. See [implementation status](IMPLEMENTATION_STATUS.md) for Windows checks.

## 2026-12-29 · Milestone 6K

Extended the redesigned Settings page and existing tray flyout. Added sign-in verification and repair, foreground activation, Reader pause acknowledgement and bounded recovery. Kept the Raw Input lease, contact snapshots, action pipeline and live revision synchronization. Reduced hidden diagnostics traffic and ended test cursor confinement on hide.

Portable tests cover the desktop controller with a fake tray, the real Settings persistence path with a fake startup entry, protocol framing, and recovery with a controllable clock. The Windows checklist covers the shell, logout, device and process behavior that these tests cannot establish.
