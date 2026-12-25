# PadX

PadX is a Windows Precision Touchpad gesture customization app built with C#, .NET 10, WPF, and MVVM. The project includes a minimal WPF shell and a console reader for validating live Precision Touchpad input.

The [architecture plan](doc/plan.md) describes the intended features and implementation milestones.

## Projects

| Project | Responsibility | References |
| --- | --- | --- |
| `PadX.Core` | Platform-independent models, action and engine contracts, and future gesture recognition | — |
| `PadX.Input` | Windows Raw Input and HidP decoding for Precision Touchpads | Input.Processing |
| `PadX.Input.Processing` | Portable report validation, frame reassembly, and capture replay | Core |
| `PadX.Reader` | Windows capture console and cross-platform replay command | Input (Windows target), Input.Processing |
| `PadX.Actions` | Windows actions for volume, brightness, shortcuts, and app launching | Core |
| `PadX.App` | WPF application lifecycle, settings, tray, and overlays | Core via `IPadXEngine` |
| `PadX.Core.Tests` | xUnit tests for Core and portable touchpad processing | Core, Input.Processing |

The shell uses a temporary in-memory implementation of `IPadXEngine`. The settings model matches the plan's JSON structure, with action descriptors kept separate from executable `IAction` implementations.

## Build and test

Install the .NET 10 SDK. From the repository root on Windows, run:

```sh
dotnet restore PadX.sln
dotnet build PadX.sln --configuration Release --no-restore
dotnet test PadX.sln --configuration Release --no-build
```

Run the shell on Windows:

```sh
dotnet run --project src/PadX.App/PadX.App.csproj
```

Run the platform-independent tests on Windows or macOS:

```sh
dotnet test tests/PadX.Core.Tests/PadX.Core.Tests.csproj
```

[Windows CI](.github/workflows/ci.yml) builds and tests the solution on `windows-latest`. The `PadX-win-x64` artifact downloads as a ZIP containing the self-contained app. Extract the ZIP on Windows and open `PadX.App.exe`.

## Capture live touchpad input on Windows

Run this from the repository root on Windows with the .NET 10 SDK:

```powershell
dotnet run --project src/PadX.Reader/PadX.Reader.csproj --framework net10.0-windows -- capture padx-touchpad-test.jsonl
```

For a laptop without the SDK, extract the `PadX-Reader-win-x64` CI artifact and run this from the extracted folder in PowerShell:

```powershell
.\PadX.Reader.exe capture padx-touchpad-test.jsonl
```

1. Use a local Windows session and confirm the built-in Precision Touchpad is enabled in **Settings > Bluetooth & devices > Touchpad**.
2. Start the reader and look for a touchpad device line with its vendor and product IDs and a decodable report layout. Move one finger from side to side and top to bottom. Check that X and Y move in the expected direction and stay within 0–1.
3. Place two or three fingers on the pad, move them, then lift them one at a time. Check that each complete frame shows distinct contact IDs and that lifts show `tip=up`. Try the same motions with another window in focus to check background capture. For a removable touchpad, reconnect it and repeat the test.
4. Press **Ctrl+C** to close the log. Return `padx-touchpad-test.jsonl` and a short recording showing the test. If no contacts appear, return the log and any console diagnostics anyway.

## Replay a capture on macOS or Windows

```sh
dotnet run --project src/PadX.Reader/PadX.Reader.csproj --framework net10.0 -- replay padx-touchpad-test.jsonl
```

The versioned JSON Lines capture includes UTC timestamps, HID device paths and IDs, per-report packet metadata, Base64 HID bytes, and completed contact frames. Replay reads the bytes with the device layout recorded during capture. The native HID parser is only used during Windows capture. Tests use synthetic packets to verify decoding and reassembly. Hardware compatibility requires a Windows capture from an actual device.
