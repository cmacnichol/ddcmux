# Contributing

Bug reports, monitor compatibility reports, and pull requests are welcome.

## Report a problem

Run `ddcmux doctor` and `ddcmux selftest`, then open an issue with:

- the monitor model and how it is connected, including any dock, KVM switch, or adapter
- the command you ran, its output, and its exit code (`$LASTEXITCODE` in PowerShell)
- relevant lines from `%APPDATA%\DdcMux\ddcmux.log`, if the file exists

**Remove monitor serial numbers and personal paths first.** Output from `ddcmux selftest`, `doctor`, `list`,
and `identify`, `--json` output, `ddcmux.log`, `config.json`, and settings snapshots can all contain
serials.

Report security problems through the [security policy](SECURITY.md) instead.

## Build and test

You need 64-bit Windows, the .NET 10 SDK, and the Visual Studio **Desktop development with C++**
workload. From PowerShell:

```powershell
dotnet test ddcmux.sln
dotnet publish src/DdcMux.Cli -c Release
./tests/New-DdcMuxProfileLauncher.Tests.ps1
./tests/Register-DdcMuxResumeTask.Tests.ps1
```

The script tests use the published executable, so publish first.

By default no test reads or writes a physical monitor, although the overlay tests briefly show windows
on your desktop. Setting `DDCMUX_RUN_HARDWARE_TESTS=1` enables tests that change real monitor brightness
and restore it. Set it only when you intend that.

## Pull requests

- Read [the architecture notes](Agent.md) first. They cover constraints that are easy to break, such as
  monitor identity, NativeAOT-safe JSON, and one-at-a-time DDC/CI access.
- Add tests for changed behavior. `FakeHardware` in `tests/DdcMux.TestSupport` simulates monitors.
- Update the README, usage guide, and built-in help when a command changes.
- Use made-up serials such as `DEMO000001` in tests and examples.

By contributing, you agree that your work is released under the [MIT License](LICENSE).
