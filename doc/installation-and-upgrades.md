# Installing and upgrading PadX 7C

This is a self-contained Windows x64 ZIP for testing. Use Windows 10 build 19041 or later or Windows 11 with a Precision Touchpad. Extract the complete archive into a new folder and run `PadX.App.exe` as your normal Windows account. Keep `reader/` beside the desktop files. No separate .NET installation, service, administrator rights or writes to the application directory are required by design.

## Upgrade or move

1. Export a trusted V2 copy and keep a separate copy of your PadX data folders. Exit PadX from the tray. Closing the window normally hides it. Stop any standalone Reader.
2. Extract into an empty folder. Avoid merging releases or replacing files while running. Keep the previous folder for rollback.
3. Start the new executable. Check Dashboard, profiles, presets and Reader status. The desktop checks the managed Reader identity before launch. Replace the entire bundle if the check fails.
4. If you use Start with Windows, check Settings and choose **Repair startup registration** if prompted. This updates the current user's Run value to the quoted executable path with `--startup`. Sign out and back in to verify. Startup policies and long paths can prevent registration.
5. For rollback, exit the new copy and reopen the old folder only if it supports your saved configuration. Check registration again. See [configuration compatibility](configuration-compatibility.md) before restoring data.

The desktop retains the session and user scoped owner mutex across releases. A second 7C launch signals only the same folder and desktop module build. If another owner has no matching activation channel, exit it and retry. A simultaneous launch during early startup may also require a retry. Older launchers retain their original behavior. Reader discovery uses the desktop base directory. The managed Reader assembly contract is 1.1.0.0. Change it and the desktop check together for breaking changes. This check complements the existing readiness and revision protocol. It does not authenticate binaries or detect every mixed dependency. Use a trusted distribution.

## Per-account files

| Location | Contents |
| --- | --- |
| `%APPDATA%\PadX` | V2 primary, backup, archives, transaction lock, temporary writes and user-created Presets |
| `%LOCALAPPDATA%\PadX` | setup-complete and expire-clipboard-24h preference markers |
| `%TEMP%\PadX` | Reader control lease keyed by Windows session |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` | Optional PadX startup entry |

The diagnostic buffer stays in memory. Choose a writable personal destination for explicit CLI recordings and exports. Standard profile directory isolation and permissions are assumed. Redirected or roaming profiles may share data for the same account across computers. Verify startup separately on each computer. Desktop and managed Reader IPC retain their user, process and session checks.

## Packaging from source

With Python 3.9+ and the .NET 10 SDK, run `python3 tools/package-windows.py` from the repository root. The current script builds the [7D setup and portable fallback](setup.md). It publishes to fresh staging, checks both runtime manifests, x64 executables, WPF and desktop WinRT dependencies, and compares extracted bytes before replacing `artifacts/PadX-7D-win-x64.zip`. It includes localizations, the license and these guides. Run the [native checks](windows-7c.md) before distribution. This milestone does not provide an installer or uninstaller.
