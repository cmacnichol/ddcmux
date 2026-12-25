# AGENTS.md

ddcmux is a one-shot Windows CLI (.NET 10, NativeAOT) that switches monitor inputs over DDC/CI. It drives
real hardware: a wrong write can leave a screen that only its physical buttons can recover.

[Agent.md](Agent.md) holds the design constraints and the reasons behind them. Read it before changing
monitor identity, VCP reads or writes, verification, JSON types, configuration, or launcher scripts.
[docs/usage.md](docs/usage.md) is the authority on what each command promises users.

## Running the executable

`ddcmux.exe` with no arguments switches every configured monitor to its next source. Treat each run as a
hardware action:

- **Read-only:** `help`, `list`, `status`, `profiles`, `doctor`, `get`, `settings inspect|diff|export`.
- **Changes monitors:** everything else, including `selftest` (moves brightness and restores it) and `setup`.
  Run these only when the user has approved that run on their monitors.
- **Isolate configuration.** Even read-only commands can create or upgrade `%APPDATA%\DdcMux\config.json`.
  Set both `DDCMUX_CONFIG_PATH` and `DDCMUX_LEGACY_CONFIG_PATH` first, following "Use a different
  configuration file" in docs/usage.md. Monitors and `ddcmux.log` are still the real ones.

For an approved write test, use brightness (VCP `10`), record the original value, and restore it. Input select
(VCP `60`) can strand a screen on another computer, and power (VCP `D6`) can need a physical power cycle.

## Build and test

Run from PowerShell; the NativeAOT link step fails from Git Bash.

```powershell
dotnet test ddcmux.sln
dotnet publish src/DdcMux.Cli -c Release
./tests/New-DdcMuxProfileLauncher.Tests.ps1
./tests/Register-DdcMuxResumeTask.Tests.ps1
```

- Run one test project at a time, or the whole solution. The projects share a machine-wide DDC lock, and only
  the solution file orders them.
- Leave `DDCMUX_RUN_HARDWARE_TESTS` unset. It turns on tests that change real brightness.
- Publishing overwrites `release/ddcmux.exe`, which the user's launchers and scheduled task may point to, so
  tell the user before you publish. The script tests need a published executable.
- Warnings are errors in `src/`.
- JSON or P/Invoke changes are verified only once the *published* executable has run them. Trimming failures
  do not appear under `dotnet test`.

## Where changes go

| Change | Also update |
|---|---|
| Command, option, or output | Help text in `src/DdcMux.Cli/Program.cs`, README, docs/usage.md |
| Serialized type | `CliJsonContext` (CLI output), `DdcMuxJsonContext` (configuration), or `SettingsSnapshotJsonContext` (snapshot files) |
| Configuration field | Schema version and migration in `src/DdcMux.Core/Config/`, with a backup of the older file |
| Writable setting | `VcpSettingCatalog`: write access and settle policy stay off until a real-monitor run is recorded in `docs/verification/` |
| Native import | Keep it in `DdcMux.Hardware`, where `NativeLibraryPolicy.cs` limits DLL loading to System32 |
| Package shipped in the executable | `THIRD-PARTY-NOTICES.txt` |
| Workflow or release step | `BuildContractTests`, docs/releasing.md |

`DocumentationContractTests` pins exact phrases in README, Agent.md, docs/usage.md, and docs/releasing.md, so
run the CLI tests after editing any of them.

Hardware access goes through `IMonitorHardware`; test decisions against `FakeHardware` in
`tests/DdcMux.TestSupport`. New tests that open a monitor use `[MonitorHardwareFact]` or
`[BrightnessHardwareFact]`.

## Rules that hold everywhere

- **Fail closed.** When a monitor, setting, or path is ambiguous, stop with an error. Never substitute a
  default monitor.
- **Identity is the EDID serial.** `\\.\DISPLAYn` is renumbered by Windows and stays out of saved state.
- **Report honestly.** Exit codes are `0` ok, `1` partial, `2` configuration or usage, `3` no monitors. An
  unverified write is never reported as verified. With `--json`, stdout is one JSON document even on failure.
- **Treat outside text as untrusted.** EDID names, snapshot files, configuration, and arguments can contain
  anything, including terminal control characters and markup.
- **Keep private data out of git.** Use made-up serials such as `DEMO000001`, and no personal paths, state
  files, or binaries. Command output, logs, and snapshots contain real serials: redact them before sharing.
- `legacy/` and `docs/specs/` are historical. Leave them as they are, and follow the code and usage guide
  where they disagree.
