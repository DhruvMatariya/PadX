# PadX implementation status

## 6J implementation status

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

## 6K background experience

The Intel macOS Release build passed with warnings treated as errors. All 480 tests passed (311 Core and 169 App). The V2 schema and example, Reader help, synthetic replay and whitespace checks passed. The self-contained x64 ZIP passed integrity checks with both executables and both runtimes present. Windows behavior still needs the checks below. Startup registration checks the Run value only. Windows can delay or disable launch, restrict foreground activation or hide the icon in overflow. Abrupt process termination can interrupt pending writes.

## 6K Windows acceptance checklist

Native checks are pending. Use a regular test account on a Windows x64 laptop with a Precision Touchpad. Back up the PadX configuration first. Save open work before testing sign-out. Use the same extracted directory for the whole run.

1. Put the ZIP in Downloads. In PowerShell run the following with an unused destination. Verify one window, one icon including overflow and the existing navigation. Leave Start Reader on. Check that Dashboard reports Running after READY and that Reader diagnostics show the saved configuration.

   ```powershell
   $root = "$env:LOCALAPPDATA\PadX Test 6K"
   Expand-Archive "$env:USERPROFILE\Downloads\PadX-6K-win-x64.zip" -DestinationPath $root
   Start-Process "$root\PadX.App.exe"
   ```

2. In Settings → Reader and startup verify startup defaults off. Enable Start PadX with Windows. Check the confirmation and inspect the one quoted path followed by --startup.

   ```powershell
   Get-ItemPropertyValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name PadX
   ```

3. Restart Windows normally. Sign in and wait for the icon. No main window should appear. Before opening PadX, check the tooltip, both level gestures and feedback. Open via double-click, inspect READY and test the existing optional level flyout via single-click.
4. Leave a draft open. Minimize and restore, then close with X and restore via Open PadX. Check that the draft survives and gestures continue. Hide while Test Touchpad is active and verify normal pointer motion. Launch the executable again while hidden and again while visible. Verify the same window and unchanged process IDs.
5. Right-click Pause Gestures. Compare the Dashboard reason, test that slides have no effect and check cursor release. Restart Reader while paused. Resume, then test fullscreen auto-pause in a browser with F11. Toggle Practice Mode from the menu, verify Settings, Dashboard and hardware behavior on new contacts. Disable it in Settings and check the menu.
6. Use Restart Reader, verify the PID changes and wait for READY. Check Dashboard Stop stays stopped and Start works. Enable recovery. With no gesture in progress, run this block once to end only the child of this installation. Inspect diagnostics, retry status, a fresh PID and working gestures. Repeat with manual pause and practice active, then clear both.

   ```powershell
   $root = "$env:LOCALAPPDATA\PadX Test 6K"
   $desktop = @(Get-Process -Name PadX.App | Where-Object Path -eq "$root\PadX.App.exe")
   if ($desktop.Count -ne 1) { throw 'Expected one test desktop' }
   $child = @(Get-CimInstance Win32_Process -Filter "Name='PadX.Reader.exe'" |
       Where-Object { $_.ParentProcessId -eq $desktop[0].Id -and $_.ExecutablePath -eq "$root\reader\PadX.Reader.exe" })
   if ($child.Count -ne 1) { throw 'Expected one bundled Reader' }
   $child | Select-Object ProcessId,ParentProcessId,ExecutablePath
   Stop-Process -Id $child[0].ProcessId -Confirm
   ```

7. Manually restart to reset the budget. Run the block four times, waiting for READY between attempts and keeping each run under a minute. Expect delays near 1, 2 and 4 seconds, then a persistent failure with manual restart available. Restart manually. Disable recovery and repeat once to verify no retry. Turn recovery back on.
8. Hide routine tray status. Confirm the icon and menu remain usable. Re-enable status. Use Settings from the tray. Verify live configuration sync, profiles, level direction and clamping, cursor lock and release, overlays, shortcuts, screenshot and Clipboard History with harmless test content. Repeat the README live sync checks.
9. Choose Exit PadX during a retry. After ten seconds verify neither process remains for the test folder. Repeat while running normally. Check that the sign-in entry remains. Disable close-to-tray and verify X also exits.

   ```powershell
   Get-Process -Name PadX.App,PadX.Reader -ErrorAction SilentlyContinue |
       Where-Object { $_.Path -like "$root\*" } | Select-Object Id,Path
   ```

10. Sign out or restart during recovery and verify no shutdown loop. On next login check a single hidden instance. Exit, move the entire folder and launch from its new path. Check mismatch reporting and Repair startup registration. Verify the new path, then disable startup. Confirm the PadX value is absent and no automatic launch occurs at next sign-in. Leave startup disabled before deleting the test folder.
