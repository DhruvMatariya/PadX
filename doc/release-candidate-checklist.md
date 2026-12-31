# PadX 1.0.0-rc.1 acceptance checklist

**Hold publication pending Windows acceptance and reviewer approval.** Use disposable standard accounts and harmless clipboard samples. Record package hashes, OS build, touchpad model, account type and redacted evidence for each scenario.

## Frozen candidate

- [x] Release build on macOS with .NET 10.0.405. Zero warnings and errors. All 340 Core and 204 App tests passed without skips.
- [x] Original RC preparation validated the V2 schema and example, Reader help and synthetic replay, simulated folder swaps and rollback. These checks cannot prove Windows behavior.
- [x] Original Windows x64 publish verified 480 desktop and 404 Reader runtime files, a 900-entry ZIP, license notices, extracted bytes, embedded removal tool and matching product and assembly versions. Later documentation edits have not been packaged.

Keep the original candidate hashes with the acceptance record. Any rebuild needs new hashes and a fresh review of affected checks.

```text
debedb2d0f5b2eaf806f3d406cd7033fe83c151a1f007ec611b45257bb817dd0  PadX-Setup-x64.exe
23bb83a07abe93e402d0036050e0c4e212a7f9ce7ab1239ec7c6496cc57afe01  PadX-1.0.0-rc.1-win-x64.zip
56aad2c2ad8244f28aa06d0ae5b703878d54afd7ae5b87c4cba452d8691f5f9e  PadX-Uninstall.exe
```

## Windows acceptance

- [ ] **Install and launch.** Verify hashes before running the unsigned setup. Test a clean account with spaces in its path and no separate .NET runtime. Check both shortcut choices, tour, first V2 creation, single-instance activation, tray and startup after sign-in. Try the portable ZIP separately. Verify foreground focus, keyboard navigation and scaling on all six pages.
- [ ] **Upgrade and repair.** Back up test data. Upgrade an installed pre-RC build, then test migration from a stopped portable copy. Compare preset files and applied settings before and after. Decline shutdown once, test held files and shortcut permission failures, then verify [recovery](setup.md). Move the portable folder and repair its startup entry. Test a second account, session isolation and incompatible Reader rejection.
- [ ] **Configuration.** Test explicit V1 CLI and current V2, missing optional fields, future schema, denied writes, missing or corrupt primary, bad backup and both damaged. Verify [preservation rules](configuration-compatibility.md). Import malformed, oversized and duplicate-key files. Review a valid export, cancel, then confirm. Changing a file after review must not substitute a new proposal. Concurrent edits must report a conflict.
- [ ] **Editing and profiles.** Compare a desktop executable with a packaged app using `Get-StartApps`. Verify fallback, profile changes on the next contact, draft discard and retention, disabled directions, preset restore and synchronization without a Reader restart. Check dirty editors after deleting their profile.
- [ ] **Physical gestures.** Confirm live contacts and preview suppression after lifting all fingers. Check both axes, direction overrides, reversal, clamping, hardware readback, overlay focus on multiple displays, tap and double-tap shortcuts, screenshot, fullscreen pause and practice. Check external mouse buttons and wheel during cursor lock. Verify pointer and modifier cleanup on lift, second finger, failure, pause, timeout and exit.
- [ ] **Privacy and IPC.** Run tests on Windows with controlled peers. Record simulated cases separately. Check unauthorized client rejection, PID and session mismatch, stale child rejection, malformed and oversized messages. Test disabled and empty history, text and bitmap previews, selection and cancellation. Confirm harmless sample content stays out of logs, history diagnostics, exports and configuration.
- [ ] **Recovery and load.** Identify the test Reader by its executable path and parent PID before interrupting only that child. Verify three retries, exhaustion, manual restart, recovery disabled and exit during backoff. With [performance sampling](development.md) compare five-minute phases of idle, movement, live diagnostics and hidden operation. Repeat navigation, restarts and overlay expiry. Check for stalled queues or sustained private byte and handle growth over another 30 minutes.
- [ ] **Removal.** Uninstall during active use. Confirm only the owned Reader stops, unrelated files survive, startup and shortcuts disappear and settings remain. Verify reinstall restores preferences. Try optional manual data removal only in the disposable account.

## Publication handoff

Use **PadX 1.0.0-rc.1 — Precision Touchpad gestures for Windows** as the proposed title and `v1.0.0-rc.1` as the proposed prerelease tag. Adapt the [release notes](release-notes.md) and include the [setup guide](setup.md), [limitations](known-limitations.md), unsigned warning, installer, portable ZIP and matching checksums. The removal utility is embedded in setup. When distributing the standalone guides, include the linked privacy and configuration guides alongside them or direct readers to the complete ZIP.

- [ ] Confirm Windows CI on the approved revision, inspect the exact release files and obtain publication approval. Block release for data loss, installation failures, stuck input, IPC or privacy failures, mismatched files or supported-hardware regressions.
