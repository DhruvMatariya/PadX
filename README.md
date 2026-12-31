# PadX

Turn the edges of your Windows Precision Touchpad into controls for brightness, volume and more. Draw your own zones, choose an action for each swipe direction, and switch layouts automatically as you change apps.

**1.0.0-rc.1** · Windows x64 · [Release notes](doc/release-notes.md) · [MIT license](LICENSE)

## Try the default layout

Start with one finger in either edge zone and slide vertically.

| Left 15% | Middle 70% | Right 15% |
| :---: | :---: | :---: |
| ↑ Brighter | | ↑ Louder |
| **Brightness** | No default assignment | **Volume** |
| ↓ Dimmer | | ↓ Quieter |

Reverse direction during a slide to fine-tune the level. Lift your finger to finish. During a slide, cursor lock can temporarily stop external mouse movement too.

## Make it yours

- Assign keyboard shortcuts to taps or browse Windows Clipboard History with a swipe.
- Create application profiles and choose a different layout for each app.
- Test gestures in practice mode, customize feedback and export settings for others to review.
- Keep gestures running in the system tray with optional sign-in startup.

See the [feature guide](doc/features.md) for examples and [privacy notes](doc/privacy.md) for clipboard and diagnostic data handling.

## Install

You need a compatible **Windows Precision Touchpad** and **Windows 10 build 19041 or later or Windows 11 on x64**. PadX includes .NET 10. It runs under your Windows account without a kernel driver or Windows service.

This is an **unsigned release candidate**. Verify the source and SHA-256 checksum before running it. Windows SmartScreen may show a warning.

- **Installer** — Run `PadX-Setup-x64.exe` as your usual account.
- **Portable** — Extract the entire `PadX-1.0.0-rc.1-win-x64.zip` into a new folder and open `PadX.App.exe`.

Exit older copies from the tray first. See [installation, upgrades and removal](doc/setup.md) or [troubleshooting and limitations](doc/known-limitations.md).

## Quick start

1. Finish the welcome tour or press Esc. On **Dashboard**, check that Reader is running and your touchpad is connected.
2. Try an edge slide. Enable **Practice mode** in Settings to test without executing actions.
3. Choose a profile in **Zone Editor**, adjust a zone and select **Apply and Save**. Assign its gesture in **Gestures & Actions**, save again and start a new contact.

Closing the window normally keeps PadX in the tray. Choose **Exit PadX** there to quit. Your [settings and presets](doc/configuration-compatibility.md) stay in your Windows profile.

## Development

PadX uses C#, .NET 10, WPF and Windows Raw Input. See [Contributing](CONTRIBUTING.md) for build and test commands and the [developer guide](doc/development.md) for architecture and diagnostics.

## License

[MIT](LICENSE) © 2026 Dhruv Matariya and Jenin Patel. Third-party components retain their own licenses.
