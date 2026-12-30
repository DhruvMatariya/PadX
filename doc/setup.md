# PadX 7D release candidate

## Install

Use a standard account on Windows x64 build 19041 or later. Keep enough free space for the download, extraction and two complete installations during an upgrade. Check the hash with `Get-FileHash .\PadX-Setup-x64.exe` against a trusted copy of PadX-7D-SHA256.txt. This is an unsigned test build. SmartScreen or organizational policy may block it. Verify the source and check with your administrator if blocked. Do not disable security controls.

Save drafts and close portable copies through the tray. Run PadX-Setup-x64.exe without elevation. Select the optional desktop shortcut and choose Install. PadX opens automatically when installation succeeds. The tour appears after each installation, including reinstalls. After you finish or skip it, subsequent launches respect Start minimized. During the tour, use Next and Back to explore the four gesture lessons. Select Get started to finish, or skip the tour with Esc. Confirm Reader readiness on Dashboard. The fixed per-account installation is `%LOCALAPPDATA%\Programs\PadX`. Both applications include their own runtime. The standalone ZIP can instead be extracted to a separate fresh folder. Never combine these folders.

## Upgrade or repair

Back up your personal PadX folders before testing. Run the new setup. Save edits before approving the desktop exit prompt within 45 seconds. Exit any other sessions or standalone Reader manually. Setup remembers the desktop shortcut choice and uses the local V2 startup preference without applying gestures. If Windows startup is blocked, check Settings and repair registration from the installed copy.

A 7C ZIP has no installer registration. Exit its desktop and Reader and install 7D separately. Keep the old ZIP for rollback. Existing settings and presets are per account and remain available. Avoid launching the old copy at sign-in. A running portable owner blocks installation until you exit it.

## Recovery

If setup reports changed or foreign items, move them to a safe folder outside the installation and retry. Do not remove the receipt. The replacement uses sibling directories on the same volume. Normal registration errors trigger rollback. Unexpected interruption may leave a staging folder or PadX.previous next to PadX. With PadX stopped, keep copies of these folders. If PadX is absent and PadX.previous is a complete previous installation, rename PadX.previous back to PadX. Otherwise move the previous and staging folders aside without merging them. Retry the trusted setup and check shortcuts and startup. If the receipt differs, preserve the affected directory under a different name before reinstalling. Never use an incomplete tree. An interrupted uninstall may require reinstalling first.

## Uninstall and optional data removal

In Windows Settings open Apps, find PadX and choose Uninstall. Confirm removal in the PadX window. Approve the desktop exit if prompted. Installed files, owned shortcuts and matching startup registration are removed. Personal configuration and presets remain for reinstallation. Windows temporary storage can retain the running removal helper and extracted .NET cache. External exports, capture logs and portable copies stay where you saved them.

For an optional full personal reset, exit all copies and uninstall first. Back up and inspect both folders below in Explorer. Move unrelated files elsewhere. Only if you explicitly want to lose all these settings, select these PadX folders, choose Delete and confirm in Explorer. Prefer the Recycle Bin. Skip this step to preserve your settings.

- `%APPDATA%\PadX` contains the V2 configuration, previous revision, recovery archives and all local presets.
- `%LOCALAPPDATA%\PadX` contains setup and clipboard cleanup preferences. This is separate from Programs.

Review any exports or diagnostic logs separately. This does not erase Windows clipboard history.

## Release engineering

The existing .NET 10 and Python toolchain can cross-publish both self-contained WinForms maintenance programs from macOS or Windows. Inno Setup provides mature installation wizards but requires a Windows compiler environment. NSIS supports cross-compilation with additional build tools and scripting. A dedicated .NET utility shares the existing local configuration reader and startup logic, allows testing the folder transaction on macOS and needs no additional installer packages. Costs include download size and custom rollback maintenance.

Run `python3 tools/package-windows.py` with Python 3.9+ and the .NET 10 SDK. Distribute the setup executable, ZIP and checksum list from artifacts with this guide. The installer embeds the verified ZIP and a separate uninstaller. It validates the ZIP digest, stages the files, inventories contents, and swaps whole directories. HKCU stores a digest of the inventory alongside uninstall metadata. This guards against accidental replacement. It cannot authenticate code against an attacker controlling the same account. The removal helper runs a temporary copy to release the installed executable. No service, elevation, process-name termination or configuration commands are used.

See [Windows acceptance](windows-7d.md) and [configuration compatibility](configuration-compatibility.md).
