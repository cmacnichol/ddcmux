# ddcmux

![Assisted with AI](https://img.shields.io/badge/Assisted%20with-AI-blue)

Switch every monitor on your desk between computers with one command or one Stream Deck button.

`ddcmux` is a small Windows command-line tool that changes monitor inputs over DDC/CI, the control
channel built into most monitors. If two computers share your screens, it moves all of them at once,
even when each monitor uses a different port for each computer.

- **One press, every monitor.** Bare `ddcmux` cycles all monitors to the next source.
- **Finds the right monitor.** Monitors are matched by the EDID serial they report, not by
  `\\.\DISPLAYn`, which Windows renumbers.
- **Checks its work.** Each write is read back and retried, and a monitor that did not switch is
  reported.
- **One file, nothing resident.** A single native executable with no installer, service, or tray icon.
- **Scriptable.** `--json` output and stable exit codes.

```text
> ddcmux status
╭──────────┬───────────────┬───────┬────────╮
│ Monitor  │ Model         │ Input │ Source │
├──────────┼───────────────┼───────┼────────┤
│ TopLeft  │ Q27G2G4       │ 17    │ Home   │
│ TopRight │ Q27G2G4       │ 15    │ Home   │
│ Main     │ Odyssey G95NC │ 15    │ Home   │
╰──────────┴───────────────┴───────┴────────╯
Active source: Home
```

ddcmux is not affiliated with NirSoft or its ControlMyMonitor utility.

## Requirements

- 64-bit Windows. Development and testing use Windows 11.
- Monitors with DDC/CI enabled. Many have a **DDC/CI** switch in the on-screen menu.
- A different EDID serial on each monitor. Setup stops if two report the same one.
- A direct connection. Some docks, KVM switches, and adapters do not pass DDC/CI through.

Input switching has been tested on a small number of monitors, and several newer commands have only
been tested against simulated ones. See [Hardware support](docs/hardware-support.md).

## Install

Download `ddcmux.exe` from the [latest release](../../releases/latest). If there is no release yet, build
it from source. The executable is not code-signed, so Windows may show a SmartScreen warning.

To build it you need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Visual Studio or
Visual Studio Build Tools with the **Desktop development with C++** workload. From PowerShell at the
repository root:

```powershell
dotnet publish src/DdcMux.Cli -c Release
```

This creates `release/ddcmux.exe`. Use PowerShell or a Visual Studio Developer Prompt, not Git Bash.

To run it as plain `ddcmux`, copy it to `%LOCALAPPDATA%\Programs\ddcmux` and add that folder to your user
`Path` under **Edit environment variables for your account**.

Avoid a new folder directly under `C:\`. By default, other people who sign in to the PC can change files
there, including a program that your buttons and scheduled task run as you.

## Quick start

First, let the setup wizard find your monitors. It names each one and asks which computer is on each
input. Allow a few minutes, because monitors answer slowly.

```powershell
.\release\ddcmux.exe setup
```

Check the result. Neither command changes anything on your monitors:

```powershell
.\release\ddcmux.exe profiles
.\release\ddcmux.exe status
```

Then switch to a source by name, using a name you chose in setup, or cycle to the next one:

```powershell
.\release\ddcmux.exe profile Work
.\release\ddcmux.exe
```

> **Before you switch:** once your monitors show the other computer, this one may no longer be able to
> reach them. Know how to change inputs with the monitor's own buttons, or run `ddcmux` on both computers.

## Common commands

| Command | Purpose |
|---|---|
| `ddcmux` | Cycle to the next source. |
| `ddcmux profile <name>` | Switch to one source. `ddcmux switch <source>` does the same. |
| `ddcmux toggle <sourceA> <sourceB>` | Alternate between two sources. |
| `ddcmux profiles` | List the sources and their cycle order. |
| `ddcmux status` | Show what each monitor is displaying. |
| `ddcmux reconcile` | Reapply the last source to any monitor that missed it. |
| `ddcmux list` / `ddcmux doctor` | List connected monitors / check the configuration. |
| `ddcmux settings adjust --all brightness -10` | Dim every monitor by 10. |
| `ddcmux power <on\|off\|toggle> <monitor\|--all>` | Turn monitors off. Turning them [back on](docs/usage.md#power) is not supported yet. |
| `ddcmux identify <monitor\|--all>` | Show which physical monitor is which. |
| `ddcmux help` | Print every command and option. |

The [usage guide](docs/usage.md) covers all commands with examples, including settings
profiles, snapshots, raw VCP access, and JSON output.

> **Warning:** `ddcmux set <monitor> D6 5` is a hazardous raw escape hatch that can leave a monitor
> unreachable until physical power cycling restores it. Use `ddcmux power off` instead.

## Stream Deck

For a button that cycles sources, point Stream Deck's **Open** action at `ddcmux.exe` with no arguments.
Open cannot pass arguments, so for a button per source, generate launchers:

```powershell
./scripts/New-DdcMuxProfileLauncher.ps1 -DdcMuxPath ./release/ddcmux.exe
```

The files are written to `%APPDATA%\DdcMux\Launchers`. They contain the path to `ddcmux.exe`, so run the
script again if you move it.

## Fix inputs after sleep

Monitors sometimes wake on the wrong input. This registers a scheduled task that runs `ddcmux reconcile`
when Windows resumes or is unlocked:

```powershell
./scripts/Register-DdcMuxResumeTask.ps1 -DdcMuxPath ./release/ddcmux.exe
```

## Configuration

`ddcmux setup` writes `%APPDATA%\DdcMux\config.json` (schema v4), so you rarely need to edit it. The
[usage guide](docs/usage.md#configuration) explains each field and has a full example.

## Exit codes

| Code | Meaning |
|---:|---|
| `0` | Success. Deliberate non-failing warnings may still be printed. |
| `1` | Partial: at least one monitor failed, the desired source could not be saved, or another `ddcmux` was using the monitors. |
| `2` | Configuration or usage error. |
| `3` | No monitors were detected. |

## Documentation

| Document | Contents |
|---|---|
| [Usage guide](docs/usage.md) | Every command, configuration, automation, and troubleshooting. |
| [Hardware support](docs/hardware-support.md) | What has been tested on real monitors, and measured speed. |
| [Contributing](CONTRIBUTING.md) | Building, testing, and reporting problems. |
| [Security policy](SECURITY.md) | How to report a vulnerability. |
| [Releasing](docs/releasing.md) | Maintainer release steps. |
| [Architecture notes](Agent.md) | Design constraints for people and coding agents changing the code. |

`docs/specs/`, `docs/research/`, and `docs/verification/` hold historical design records, which use
the tool's former name, `cmm`. `legacy/` holds the PowerShell version it replaced, which is not
supported.

ddcmux is developed with the help of AI coding tools.

## License

ddcmux is available under the [MIT License](LICENSE). The executable includes third-party software
listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
