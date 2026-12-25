# PadX

PadX is a Windows Precision Touchpad gesture customization app built with C#, .NET 10, WPF, and MVVM. The current milestone establishes the solution, shared contracts, and a minimal WPF shell.

The [architecture plan](doc/plan.md) describes the intended features and implementation milestones.

## Projects

| Project | Responsibility | References |
| --- | --- | --- |
| `PadX.Core` | Platform-independent models, action and engine contracts, and future gesture recognition | — |
| `PadX.Input` | Windows Raw Input and Precision Touchpad contact reading | Core |
| `PadX.Actions` | Windows actions for volume, brightness, shortcuts, and app launching | Core |
| `PadX.App` | WPF application lifecycle, settings, tray, and overlays | Core via `IPadXEngine` |
| `PadX.Core.Tests` | xUnit tests for Core | Core |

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
