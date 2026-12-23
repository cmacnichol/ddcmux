# Legacy — PowerShell module

This is the prior PowerShell implementation. The supported Phase 2 interface is the native
`ddcmux.exe`; use the [repository README](../README.md) and
[native usage guide](../docs/usage.md) for its safe-settings capabilities and current
instructions.

The legacy module remains for existing workflows, but it does not document or expose the Phase 2
native settings profiles, snapshots, managed power, or identification.
Do not treat this directory as current native-command guidance.

## Layout

| Path | What it is |
|------|------------|
| `CMM.ps1` | CLI entry point for Stream Deck and macro pads |
| `ControlMyMonitor/ControlMyMonitor.psm1` | The module |
| `ControlMyMonitor/ControlMyMonitor.psd1` | Manifest |
| `ControlMyMonitor/CmmNative.cs` | Win32 interop — CCD topology + dxva2 DDC/CI |

## Use `ddcmux` instead

Each old command has a replacement. Run these from the repository root, or drop the path if
`ddcmux.exe` is on your `Path`:

| Old command | New command |
|---|---|
| `CMM.ps1 -Apply "Work"` | `ddcmux profile Work` |
| `CMM.ps1 -ProfileA "Work" -ProfileB "Home"` | `ddcmux toggle Work Home` |
| `CMM.ps1 -SetMonitor "Main" -SetInput "HDMI 1"` | `ddcmux set Main 60 17` (use your monitor's input number) |
| `CMM.ps1 -Diagnose` | `ddcmux list` and `ddcmux doctor` |
| `New-CMMShortcut -Name 'Work' -Apply 'Work'` | `scripts/New-DdcMuxProfileLauncher.ps1` |

```powershell
.\release\ddcmux.exe list
.\release\ddcmux.exe doctor
.\release\ddcmux.exe toggle Work Home
```

To replace the old Stream Deck `.bat` files, generate a launcher for each profile and point the
buttons at the new `.cmd` files:

```powershell
./scripts/New-DdcMuxProfileLauncher.ps1 -DdcMuxPath ./release/ddcmux.exe
```

For a toggle button, see [Stream Deck buttons](../docs/usage.md#stream-deck-buttons).

Until you replace them, keep this folder where it is. The old `.bat` files contain the full path to
`CMM.ps1` and stop working without a message if it moves.

## `CmmNative.cs` is not throwaway

The native design ports this file almost verbatim into `DdcMux.Hardware`. It carries several fixes that
cost real debugging time and are easy to reintroduce:

- P/Invoke callbacks handed to `EnumDisplayMonitors` must be kept alive past the call, or the GC can
  collect them mid-enumeration (seen as `Open()` failing ~1 in 60, plus a phantom display path).
- `Open()` retries 3× because opening a physical monitor fails intermittently on healthy displays.
- CCD paths with an empty source name must be skipped, and duplicates collapsed by GDI name.
- The `MONITORINFOEX` / `DISPLAYCONFIG_*` struct layouts are verified against real hardware.

Read `../Agent.md` before changing any of it.

## State lives outside the repo

`%APPDATA%\ControlMyMonitorWrapper\` holds `config.json`, the compiled `CmmNative.dll`, `error.log`,
and `Shortcuts\`. `ddcmux` uses `%APPDATA%\DdcMux\` and imports a copy of `config.json` on first
run, leaving this folder untouched.
