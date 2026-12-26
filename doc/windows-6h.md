# PadX 6H implementation status and Windows checks

The desktop includes AppsFolder discovery, per-direction editing, setup and a live Reader diagnostics page. Portable tests cover the data models, engine, pipe transport, navigation, setup marker and compatibility. WPF, Shell and touchpad behavior require an actual Windows session. Record the OS build, touchpad model, application versions, observed results and failures for each run.

## Prepare the build

- [ ] Extract the entire x64 ZIP. Keep the bundled reader folder beside PadX.App.exe. Start the desktop as a normal user. Confirm one Reader and note its PID.
- [ ] Test a fresh Windows account and a user with existing V2 settings. Confirm the default and saved profiles are intact. Check that skipping setup hides it on relaunch and that Get started reopens it. Follow the guide to start Reader, detect the pad, select an app, save a gesture and test it.
- [ ] On Dashboard verify connection, active profile, Start, Stop, advanced Restart, logs, revision and both navigation buttons. Check manual startup with Reader auto-start disabled.
- [ ] On all six pages check minimum, normal and maximized sizes, display scaling, keyboard focus, Tab, Shift+Tab, Enter, dropdowns, selected and disabled contrast, scroll access, and confirmation dialogs.

## Applications and editing

- [ ] Search for WhatsApp on a machine where it is installed. Compare the shown package identity with the result of the PowerShell command below. Repeat with another Store application and a classic desktop app. Verify icons, duplicate handling, refresh, no-results and an inaccessible or missing target.
- [ ] Add multiple applications, including a portable executable through Advanced, to a profile. Check duplicate rejection, rename, disable, delete confirmation and persistence. Verify the fallback profile stays protected.
- [ ] Give WhatsApp and the fallback distinct actions. Bring WhatsApp to the foreground, swipe, and verify the profile in recent activity. Repeat with the second Store app, an unmatched app, and a disabled profile. Check foreground changes during and between contacts.
- [ ] In Zone Editor move, resize, add, remove and toggle zones. Decline a dirty profile switch, then accept it. Check Restore Default Zones and Configure gestures for a saved zone.
- [ ] In Gestures & Actions verify independent Up/Down and Left/Right choices for their corresponding axes. Check legacy defaults, explicit unassignment, disabled overrides, reset, advanced sensitivity and feedback. Save and verify the exact revision in Dashboard diagnostics with the same Reader PID. Stop Reader, save again and confirm the next start loads the change.
- [ ] In Settings check practice, fullscreen pause, cursor lock, launch preferences, feedback, sensitivity and restoration. Confirm all saved changes survive relaunch.

~~~powershell
Get-StartApps | Where-Object { $_.Name -like '*WhatsApp*' } | Format-List Name, AppID
~~~

## Test Touchpad and hardware

- [ ] Open Test Touchpad by both routes. Check that opening it alone changes no levels. Verify finger IDs, corners, edges, position percentages, trails, direction, zone, release and multiple contacts. Check second-finger cancellation, cross-axis cancellation and out-of-zone status.
- [ ] In Live Test verify slide lock, selected action, increase/decrease, reversal, clamping, actual Windows volume and brightness, readback overlay and cursor release. Check practice and fullscreen suppression. Compare event timestamps and failure descriptions with Reader diagnostics.
- [ ] Choose Configuration Test and lift all fingers. Wait for Preview only. Change the profile, zone and direction selectors and verify predictions. Perform physical swipes and check that neither hardware level changes and the pointer remains free. Leave the page and verify normal behavior on the next contact.
- [ ] Stop, restart and unexpectedly terminate Reader during testing. Confirm stale indicators clear, preview confirmation disappears, and fresh events resume after restart. Recheck device disconnect/reconnect where available. Check long swipes and rapid multi-touch for responsiveness and bounded history.

## Limits

Windows may omit a packaged app, expose only a shared host, or deny process access. AppsFolder can list an app without a usable identity. The same executable basename still matches across classic installation paths. Recent activity is a bounded sample of transitions. Very brief contacts can appear in history between rendered frames. A Reader process restart opens a new pipe. If only the pipe breaks, use Dashboard recovery to restart Reader. Live gestures continue independently when diagnostics are unavailable.
