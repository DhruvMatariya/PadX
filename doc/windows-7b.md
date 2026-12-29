# PadX 7B Windows acceptance checklist

All native checks are pending. Use a standard account in a disposable Windows x64 test profile, an ordinary user-writable private directory, a Precision Touchpad and harmless clipboard samples. Keep your daily installation and its configuration separate. Do not elevate. Exit any running PadX through its tray before starting.

## Start and inspect

Place the ZIP in Downloads and choose a new folder. In PowerShell run

```powershell
$root = Join-Path $env:LOCALAPPDATA 'PadX 7B Test'
Expand-Archive "$env:USERPROFILE\Downloads\PadX-7B-win-x64.zip" -DestinationPath $root
Start-Process "$root\PadX.App.exe"
Get-Process -Name PadX.App,PadX.Reader | Select-Object Id,SessionId,Path
```

1. Confirm one desktop and one bundled Reader, in the same session, with the expected paths. Check Dashboard for the saved revision and Running after READY. Open a second time and verify the same process IDs. Exercise tray Open, Pause/Resume and Practice. Check that sign-in startup is unchanged.
2. Verify visible touch diagnostics, configuration preview, hidden tray operation and restoration. Restart Reader five times. The child PID should change. Diagnostics must reconnect with no stale dots or old preview state. When testing multiple sessions, use a separate standard account and verify each session sees only its own Reader. A visual check cannot prove pipe authentication.
3. In the disposable profile, enable Windows Clipboard History and PadX clipboard gestures. Use two harmless, distinctive text samples. Preview, cancel and commit changes in turn. Check only the selected item becomes current. Inspect Reader diagnostics for absence of the text samples. Disable history and retry. Expect an actionable error, no successful selection and normal cursor movement. Restore the original preferences.
4. Verify volume and brightness against Windows readback. Disconnect an optional audio output and check default-device behavior. Test fullscreen pause with F11, app profiles, overlays and a harmless shortcut in a test document. Verify no stuck modifiers or cursor confinement on interruption, cancellation or exit. Keep the existing [7A performance checks](windows-7a.md) available for regressions.

## Files and recovery

5. Export a known good configuration to a new file. Inspect it for unintended local data. In Settings review a valid shared document, cancel, then review and confirm a safe one. Check Reader acknowledgement and verify that an in-progress contact keeps its initial assignment. Check the Windows startup preference remains local.
6. Prepare these inert invalid files outside the active store.

```powershell
$cases = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))
Set-Content "$cases\truncated.padx" '{"schemaVersion":2,' -Encoding UTF8
Set-Content "$cases\future.padx" '{"schemaVersion":999}' -Encoding UTF8
Set-Content "$cases\duplicate.padx" '{"schemaVersion":2,"schemaVersion":2}' -Encoding UTF8
[IO.File]::WriteAllBytes("$cases\large.padx", [byte[]]::new(4194305))
```

   Import each through the normal review dialog. Verify a clear refusal, no partial preview or replacement, and unchanged active settings and Reader revision. Export to an existing test file and verify it stays intact. Use a read-only test destination to verify a failed save reports an error.
7. Verify the legacy CLI with a known valid V1 file after exiting desktop PadX. Replace the sample path with the test file path. End with Ctrl+C.

```powershell
& "$root\reader\PadX.Reader.exe" control --config "$cases\settings-v1.json" --practice
```

8. Exit PadX. In this extracted test copy only, move the bundled executable aside temporarily. Verify a useful failure, no substitute Reader and a responsive desktop. Exit and restore the original file before continuing.

```powershell
Rename-Item "$root\reader\PadX.Reader.exe" 'PadX.Reader.exe.held'
Start-Process "$root\PadX.App.exe"
# After checking the error and choosing Exit PadX
Rename-Item "$root\reader\PadX.Reader.exe.held" 'PadX.Reader.exe'
Start-Process "$root\PadX.App.exe"
```

9. Use the owned-child crash test in IMPLEMENTATION_STATUS.md with this test folder. Check recovery, old-session cleanup, retry limits and manual restart. Exit with diagnostics and a clipboard preview in progress. Verify that both processes and all overlays disappear. Test sign-out with recovery pending. Restore startup preferences before removing the test copy.
10. With the .NET 10 SDK and source checkout, run the Release suite. The diagnostic reconnect test uses real Windows client PID/session checks on Windows. Identity mismatch and stale-session tests use controlled inputs. Record OS build, account elevation, PadX build, pass/fail and redacted diagnostics for each item. No test here establishes binary authenticity or protection against an administrator.
