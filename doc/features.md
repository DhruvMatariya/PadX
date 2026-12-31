# Using PadX

## Getting started

On Dashboard, expand **Get started** to return to setup at any time. Start Reader and check for **Touchpad connected**. Use the default layout or pick an installed app, save a profile, and open **Configure gestures**. Choose a zone, swipe direction, action and operation, then **Apply and Save**. Open **Test Touchpad** to see finger IDs, positions, trails, current zones and recent activity. Skip or finish setup to remember your preference. Setup uses its own local marker and never creates or resets your gesture settings.

**Live Test** observes normal Reader operation, including real level changes. **Configuration Test** offers a read-only prediction for the selected saved profile, zone and direction. For a physical test, lift all fingers and wait for **Preview only** before swiping. Reader suppresses actions and cursor lock for new contacts in confirmed preview. Physical contacts follow the foreground app. The dropdowns only change the prediction. Leaving the page or disconnecting diagnostics restores normal handling for subsequent contacts. If the preview is waiting or disconnected, normal gestures can still run.

## Edit touchpad zones

Open **Zone Editor** to add, rename, enable, disable, or delete zones in a draft of the selected profile. Use **Editing profile** to choose which layout to change. Select a zone on the map or in the list. Drag its body to move it, drag an edge or corner handle to resize it, or type normalized X, Y, width, and height in **Zone properties**. Coordinates run from 0 to 1 from the top left. New zones use a minimum width and height of 0.02. Existing smaller zones can keep their current dimensions. Press **Esc** during a drag or resize to restore the starting rectangle.

**Apply and Save** validates the draft, saves it, and updates the desktop and its running Reader. Switching profiles with unapplied edits asks for confirmation. If a newer configuration conflicts with the draft, **Load Active Layout** offers to discard it. **Restore Default Zones** prepares the built-in layout for review, including after custom zones have been saved. Matching zones keep compatible assignments. Review the confirmation before replacing custom zones or removing incompatible assignments.

## Configure gestures and actions

Each swipe direction has a separate assignment. Earlier V2 shared slides remain effective until overridden. Choose **Use zone default** to inherit a shared action or **Unassigned** to explicitly block it. There is no automatic rewrite of existing profiles.

Open **Gestures & Actions**, choose the profile and zone, and select a gesture. **Volume** or **Brightness** on a direction overrides the shared slide. **Unassigned · do nothing** blocks that direction, as does disabling its assignment. Choose **Use zone default** to let the shared slide take over. Hold assignments remain stored only. Volume and brightness currently run on slides. **Restore Default Assignments** prepares the selected zone’s factory bindings in the draft.

**Tap shortcuts.** Choose **Single tap** or **Double tap → Keyboard Shortcut → Record Shortcut**. Press the combination or use the key picker for combinations intercepted by Windows. Confirm, then **Apply and Save**. A tap sends keys to the focused app after release. With double tap assigned, allow 300 ms for the second release. Practice mode and confirmed Configuration Test suppress actions. Release held modifiers before tapping. Windows can block simulated input into elevated apps.

**Clipboard History.** Use the bundled desktop and Reader on Windows 10 version 2004 or later, including Windows 11. Enable history in Windows Settings → System → Clipboard and enable **Allow Clipboard History gestures** in PadX Settings. Then assign **Clipboard History** to each desired swipe. For **Slide left** and **Slide right**, create a wide horizontal zone in Zone Editor, for example along the top. Tall zones offer **Slide up** and **Slide down**. Choose **Previous item** or **Next item** independently for each swipe. Left and up default to previous, right and down to next. Save again. Slide to open the preview, reverse to move back through the list, and lift to copy the highlighted text or bitmap image. Paste yourself with Ctrl+V. After copying, the bottom-right history panel stays open for five seconds. Hover to keep it open, scroll to browse, or use the × to remove a row from Windows history. Image thumbnails are decoded in memory only. Touch with a second finger to cancel. Speed defaults to 12 rows per usable zone length and accepts 1–50. PadX selects the original Windows history item without saving an image file. Other formats, including files, are labelled as unsupported.

**Settings → Clipboard history → Manage clipboard** lets you refresh the list, remove an item, or clear all listed items after confirmation. These changes affect Windows history across apps. Optional 24-hour cleanup removes each item once it reaches 24 hours, including older items already present when enabled. Pinned items may also be deleted. PadX checks every minute while running and on activation, and catches up on launch if Windows grants access. This device-local preference is separate from gesture settings.

History gestures are off by default. PadX reads Windows history on demand and displays short previews that may contain sensitive text. It keeps no history database and sends no clipboard content to Reader or diagnostics. Windows may deny background access, including when another app has focus. PadX shows a notice and leaves the clipboard alone on denial. Native behavior still needs Windows verification.

For a directional Volume or Brightness slide, choose **Increase** or **Decrease** under **Operation**. For example, on a horizontal zone set Left to Volume / Increase and Right to Volume / Decrease, or swap the two operations. Existing configurations and shared slides use Left and Up to increase, Right and Down to decrease. Reversing during a swipe reverses the current adjustment. Update the desktop and Reader together before using explicit operations.

For level controls, leave sensitivity blank to inherit from the zone, profile, global settings, or built-in default, in that order. Sensitivity uses percentage points per usable zone length. Each binding can also set level limits, override feedback, and configure cursor locking subject to the global cursor-lock setting.

**Apply and Save** waits for the desktop-owned Reader to acknowledge the saved revision. If Reader is stopped, the next start loads it. If live sync fails after saving, PadX retries automatically while Reader is running. The Dashboard provides **Reader diagnostics → Restart Reader** for recovery.

**Reset Selected Gesture** restores only the selected assignment. A direction can inherit its original factory shared action if that shared action is still in use. If the shared action has been customized, Reset restores the factory action for the selected direction without changing the shared assignment. Other unapplied edits remain in the draft. **Reset Draft** still discards unapplied edits across the editor.

## Manage application profiles

Store apps are matched by the Windows application ID when available. Windows may hide an app or expose a host process without that identity. Entries with insufficient identity information are marked unavailable. Update PadX and Reader together to use packaged profiles.

Open **Application Profiles**, search for an app and select it. Choose **New Profile** to use its name and matching rule, or select an existing profile and use **Add selected app**. Repeat for additional apps. Give the profile a name. Use **Advanced → Browse for executable** for portable Windows apps or **Refresh** after installing software. You can also type a basename under the manual entry option. New profiles copy the current applied default layout and assignments. Each gets a stable ID that stays the same when renamed. Select **Apply and Save** to save profile changes before editing its zones and actions in the other pages. Profile metadata, zones, and assignments are all part of the same V2 configuration.

Names match the foreground executable exactly, ignoring case. A browser rule applies to all sites in that browser. The manager prevents new duplicate rules. If a loaded V2 file already contains duplicates across profiles, the first enabled match in list order wins. An unknown, inaccessible, or unmatched executable uses the always-enabled default fallback. Disabled profiles stay editable. Confirming **Delete Profile** immediately saves the deletion and syncs Reader. Other draft edits stay unsaved. Deleting a new unsaved profile only discards that draft.

Applied profiles appear in the selectors without restarting. If a selected profile is removed, clean editors return to the default. Declining to discard a deleted profile’s unsaved edits keeps a detached draft with saving blocked. Clean editors follow the last selected saved profile when navigating between the profile and editing pages. An editor with an unapplied draft keeps its current selection until you apply it or confirm a profile switch. Dashboard always previews the default layout. After an acknowledgement, the next contact uses the newly saved profile configuration. A contact already down finishes using the configuration it started with.

## Presets and sharing

Open **Settings → Presets & sharing → Manage presets…**. Let automatic settings saves finish first. Apply any zone, profile or gesture drafts you want to include.

- **Save current as preset** captures all applied V2 settings. Enter a unique name and optional description. Select a preset by typing its name in the list. Rename or delete it here. Deletion requires confirmation and leaves the active configuration alone.
- **Review preset** or **Review factory defaults** shows what would replace the entire configuration. Factory defaults also remove application profiles. Save a preset first if you want to return to your layout.
- **Export configuration** writes the applied snapshot as a new UTF-8 JSON file with a `.padx` extension. Choose a new local filename. Send that file to another user with a compatible PadX desktop and Reader. Check labels, application identifiers and shortcuts for private information before sharing. The file is plain text.
- **Import configuration** opens a local `.padx` file for review. Inspect counts, app matches, settings, warnings and shortcuts. Cancel leaves everything unchanged. **Apply and save** asks for confirmation before replacing all profiles, zones and preferences. Gestures already underway finish with their previous settings.

Presets live under `%APPDATA%\PadX\Presets`. Local descriptions, diagnostic data, clipboard contents, Windows cleanup preferences and runtime state stay out of exports. File sharing requires V2. Legacy V1 remains available through Reader’s explicit configuration switch.

## Global Settings

Settings covers brightness and volume sensitivity, on-screen feedback, cursor lock, fullscreen auto-pause, practice mode, and desktop launch preferences. Settings saves valid changes automatically. Restore global defaults saves the built-in values after confirmation and keeps profiles and assignments. Opening minimized and starting Reader automatically apply the next time PadX opens. PadX loads saved settings on every launch.

With fullscreen auto-pause on, the foreground fullscreen window blocks new gestures. A gesture in progress can finish. Leave fullscreen and lift your finger before starting another gesture. Dashboard displays the pause reason. The desktop confirms the saved configuration revision when Reader starts.

## Run PadX in the background

In **Settings → Reader and startup**, enable **Start PadX with Windows** for sign-in launch. Leave **Start Reader when PadX opens** on for gestures. Sign-in always starts hidden. **Open PadX minimized** hides the window on manual launch after the welcome tour. Launching the same copy again opens the existing window.

Minimize or close the window to keep gestures running. Turn off **When I close PadX, minimize it to the system tray** for exit on X. Double-click the PadX icon (check notification overflow) to restore your window. Single-click opens configured level controls or the window. Right-click for Open PadX, Pause/Resume Gestures, Practice Mode, Restart Reader, Settings and Exit PadX. Turning off tray status hides routine status text while keeping the icon and failure information accessible.

Manual pause lasts across Reader restarts within this desktop session. Resume still respects fullscreen rules. Practice Mode saves through Settings and applies to fresh contacts. Automatic recovery defaults on and tries after 1, 2 and 4 seconds following an unexpected exit. After three unsuccessful attempts use Restart Reader. **Exit PadX** stops both processes and leaves sign-in preferences intact.

Startup uses one per-user Run value. Settings checks registration at launch. After moving a portable folder, run the new executable and use **Repair startup registration** if prompted. Windows startup policy or Task Manager can still prevent a registered program from running. Disable startup before deleting the ZIP installation. Presets and imports retain local sign-in consent.
