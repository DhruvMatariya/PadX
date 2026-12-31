# Security and privacy

PadX runs under your Windows account. It uses Raw Input to read touchpad contacts and resolves foreground application identity locally. PadX has no cloud telemetry, kernel driver or service. Performance counters are disabled unless a developer opts in with `PADX_PERF=1`.

Clipboard History is optional and depends on Windows settings. Previews can reveal sensitive text. Selecting, deleting or clearing entries affects the Windows clipboard. Windows sync and retention settings are separate. PadX does not maintain its own clipboard history database. Review optional cleanup preferences before enabling them.

Profiles and presets may identify apps and keyboard shortcuts. Inspect shared configurations before applying them. Only use trusted packages. The release checksums help detect changes when obtained from a trusted source. They do not authenticate the publisher.

Diagnostic output can include paths and device identities. Explicit command-line captures can contain raw touchpad data. Never publish private captures, clipboard contents or unredacted settings. Use a private contact with the maintainers for sensitive reports.

See [storage and removal](setup.md) for personal data locations.
