# Contributing to PadX

Use a topic branch and submit a pull request against main. Include the behavior being changed, a reproducible test and any Windows-only checks still pending. Keep hardware APIs out of portable Core logic. Preserve user data, V2 compatibility and existing safety checks. Use disposable settings and redact diagnostic data. Do not commit captures, binaries, credentials or personal configurations.

With the .NET 10 SDK, run from the root

```sh
dotnet build PadX.sln -c Release
dotnet test PadX.sln -c Release --no-build
git diff --check
```

For a new release build only, run `python3 tools/package-windows.py`. It replaces outputs for that version. Preserve any frozen candidate first. Packaging requires Python 3.9+ and access to Windows runtime packs. The script builds self-contained Windows x64 targets, verifies the ZIP and embeds it with a standalone removal utility in setup. Find the release set in the version folder under artifacts. Source builds on macOS do not establish Windows runtime behavior.

Set the public release and numeric compatibility revision in Directory.Build.props. Use a distinct fourth numeric component for incompatible Reader builds. Update the fixture versions, public docs and CI upload patterns when changing versions. The Windows desktop and Reader use matching assembly versions. RC1 supersedes the historical Reader-only 1.1.0.0 compatibility marker. The configuration version is independent.

See the [developer guide](doc/development.md) for architecture, diagnostic commands, security boundaries and performance testing. Record Windows results in the [release checklist](doc/release-candidate-checklist.md).
