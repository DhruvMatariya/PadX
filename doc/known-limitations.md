# Known limitations and troubleshooting

- **Installer blocked.** RC1 is unsigned. SmartScreen and managed-device policies can prevent launch. Verify the file source and checksum. Do not bypass security policies.
- **Reader unavailable.** Exit other copies from the tray and stop any standalone Reader. Reinstall the complete package or extract the ZIP into an empty folder. On Dashboard choose Start or Restart. A running Reader and a connected Precision Touchpad are separate conditions.
- **No contacts.** Confirm that Windows recognizes a Precision Touchpad. Check physical input under Test Touchpad. A conventional mouse or a legacy touchpad driver cannot supply the required contacts.
- **No action.** Check pause, practice mode, fullscreen rules, the foreground profile, direction and enabled bindings. Lift all fingers after saving. Live testing can change real system settings.
- **Brightness or volume unchanged.** Brightness needs a supported display provider and may move in hardware steps. External monitors may not respond. Volume controls the default multimedia output. Check the Windows output device and mute state.
- **Clipboard unavailable.** Enable Clipboard history in Windows Settings and in PadX. Windows policy may disable it. Shortcut delivery may be restricted by application privileges. Foreground identity may be unavailable for some packaged apps.
- **Mouse stops moving during a slide.** Cursor lock includes external mouse movement. Lift your finger or disable cursor lock in Settings.
- **Startup points to an old copy.** Exit it, start the correct copy and repair startup registration in Settings. Check Windows startup policy.
- **Configuration error.** Keep the primary and backup before attempting [recovery](configuration-compatibility.md). For interrupted setup, follow the [installation guide](setup.md).

RC1 has not completed native installation, upgrade, accessibility, multi-account or hardware acceptance. Keep a backup and report reproducible issues without sensitive data.
