# Milestone 6I implementation status and Windows checks

The desktop, Reader, V2 schema and portable tests include profile synchronization, tap shortcuts and opt-in Clipboard History. The macOS tests use fake key injection and history objects plus a real local pipe. They cannot verify native history access, key delivery, WPF presentation or touchpad behavior. **Windows hardware verification is pending.**

## Prepare the laptop

Use Windows 11 or Windows 10 build 19041 or later. Close older PadX and Reader processes. Back up existing settings and use harmless test content. Extract the entire x64 archive, including its reader directory. Run these commands in PowerShell from the extracted folder.

```powershell
Get-CimInstance Win32_OperatingSystem | Select-Object Caption,BuildNumber
Test-Path .\reader\PadX.Reader.exe
Start-Process .\PadX.App.exe
Start-Process notepad.exe
```

Use a normal user session. In Dashboard confirm Reader is running and the touchpad is detected. Exit practice mode and Configuration Test before live tests. After each save check Reader details for synchronization. Note the OS build, foreground application, applied revision and pass/fail for each section. Keep clipboard contents out of shared reports.

## Profiles

- [ ] Create a profile for a known editor using Application Profiles. Apply and immediately open Gestures & Actions, Zone Editor and the Test Touchpad prediction list. Confirm the new profile appears without a restart.
- [ ] Rename one of its zones and save. Choose that zone in Gestures & Actions, set a distinct action, sensitivity and enabled state, save and return to Zone Editor. Verify the same selection. Compare with the default and a second profile.
- [ ] Leave a dirty draft and create another profile. Check that the new name appears while the draft remains intact. Decline a switch and verify edits survive. Confirm a switch and check the replacement layout.
- [ ] Restart PadX. Verify saved assignments, stable identity and isolation. Confirm deletion of the selected saved profile and check that clean selectors return to default immediately without another Apply. Restart to confirm persistence. With a dirty editor decline discard and verify that the deleted profile cannot be saved over the default.

## Tap shortcuts

- [ ] Assign left Single tap to Ctrl+C and right Single tap to Ctrl+V. Confirm recording, clear and replace the combination, and save. Try the manual picker for Alt+Tab or Win+V. Confirm invalid combinations cannot be saved.
- [ ] Select harmless text in the target editor. Tap left, move the caret and tap right. Confirm copy and paste happen once after release with the editor still focused. Type normally to check modifier cleanup.
- [ ] Configure a double tap on the same zone with a distinct effect, such as Ctrl+A. A single tap waits about 300 ms. Two close releases within that interval should select all once. Check the old clipboard is unchanged.
- [ ] Test hold, sideways cancellation, second finger, disabled and unassigned taps. Repeat in practice mode, confirmed Configuration Test and fullscreen auto-pause. Confirm no keys are sent.
- [ ] Switch between the matching app and an unmatched app to check profile-specific behavior. Windows may block key injection into elevated windows.

## Native Clipboard History

- [ ] Enable Windows Settings → System → Clipboard → Clipboard history. Turn on Allow Clipboard History gestures in PadX Settings and save. Assign Slide up and Slide down separately on a vertical zone. Try different speeds. Add a wide top zone and assign Slide left to Next item and Slide right to Previous item. Verify both directions, reverse mid-swipe, then swap the assignments and repeat after restarting.
- [ ] Copy at least five distinct harmless snippets from two applications, including long and multiline text. Check Windows history independently, close its interface and return focus to the editor.
- [ ] Swipe with PadX in the background. Verify real entries, bounded previews, highlighted middle row, count, no focus change and no simulated paste. If denied, repeat with PadX focused and record the difference. A denial is a limitation to investigate, not a successful selection.
- [ ] Move slowly in each direction, reverse, reach both ends, then lift on a different row. Paste manually with Ctrl+V in the editor. Compare the complete pasted content with the original, including line breaks and text beyond the preview.
- [ ] Set a known current clipboard item, navigate away and touch with a second finger. Verify the overlay disappears and Ctrl+V still pastes the previous item. Repeat with Reader stop, forced Reader exit and restart. Verify a fresh session opens after restart.
- [ ] Copy an image. An image-only item should be labelled unsupported and leave the clipboard unchanged on lift. Try deleting an item during selection if possible. Check for an unavailable-item notice.
- [ ] In a disposable test account, try empty history, Windows history disabled and PadX support disabled. Check for an explanation on empty/disabled Windows history and no history access when PadX support is off.
- [ ] Inspect Reader diagnostics, Test Touchpad history, exported settings and saved configuration for the harmless test strings. None should be present. Check that private content vanishes from the overlay after cancellation.

## Existing behavior

- [ ] Check brightness, volume, feedback, reversal and clamping on the default profile. Verify the cursor releases after lift, cancellation, pause and exit.
- [ ] Change an assignment while Reader runs. Verify acknowledgement and behavior on the next landing, including after restart.
- [ ] Check fullscreen pause and resume, Test Touchpad positions and recent activity, preview suppression, manual Reader stop/start and clean application shutdown.
