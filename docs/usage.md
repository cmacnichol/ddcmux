# `ddcmux` usage guide

This guide covers every `ddcmux.exe` command. For installation and a first run, start with the
[README](../README.md).

The examples assume `ddcmux.exe` is on your `Path`; otherwise use its location, such as
`.\release\ddcmux.exe`. Serial numbers are made up. The output comes from the real commands running
against simulated monitors.

**Contents:** [Concepts](#concepts) · [Commands](#commands) · [Setup](#guided-setup) ·
[Switching](#switching-inputs) · [Settings](#direct-settings) ·
[Settings profiles](#settings-profiles) · [Snapshots](#snapshots) · [Power](#power) ·
[Identification](#identification) · [Raw VCP](#raw-vcp-access) · [JSON](#json-output) ·
[Automation](#automation) · [Configuration](#configuration) · [Exit codes](#exit-codes) ·
[Troubleshooting](#troubleshooting) · [Limits](#scope-and-limits)

## Concepts

| Term | Meaning |
|---|---|
| Source | A computer or device you switch to, such as `Home` or `Work`. |
| Alias | Your name for a monitor, such as `TopLeft`. |
| Input profile | The input each monitor uses for one source. `ddcmux profile Work` applies it. |
| Settings profile | Saved monitor settings, such as brightness. Separate from input profiles: applying one never changes the other. |
| Snapshot | A file with a monitor's current settings, for backup or comparison. |
| EDID serial | The serial number a monitor reports. `ddcmux` uses it to recognize each monitor. |
| VCP code | The number DDC/CI uses for a monitor control, such as `10` for brightness. |

## Commands

| Command | Purpose |
|---|---|
| `ddcmux` | Cycle to the next configured source; the default Stream Deck action. |
| `ddcmux profile <name>` | Apply one named input profile; the same mapping `ddcmux switch` uses. |
| `ddcmux profiles` | List input profiles and the order bare `ddcmux` cycles through them. |
| `ddcmux switch <source>` | Select a source on every monitor that maps it. |
| `ddcmux toggle <sourceA> <sourceB>` | Alternate between two sources. |
| `ddcmux status` | Show the current input and source of each configured monitor. |
| `ddcmux reconcile [source]` | Reapply the named source, or the last requested one, only where needed. |
| `ddcmux list` | List connected monitors and their identities. |
| `ddcmux doctor` | Check the configuration against connected monitors. |
| `ddcmux setup` | Name monitors and map their inputs to sources interactively. |
| `ddcmux selftest` | Test DDC/CI using brightness only, then restore the original values. |
| `ddcmux get <monitor> <vcp>` | Read a raw VCP code. |
| `ddcmux set <monitor> <vcp> <value>` | Write a raw VCP value. |
| `ddcmux settings inspect <monitor\|--all>` | Read each supported setting. |
| `ddcmux settings adjust <monitor\|--all> <setting> <delta>` | Raise or lower a setting. |
| `ddcmux settings cycle <monitor\|--all> <setting> <value> <value> [value...]` | Step through a list of two or more values. |
| `ddcmux settings profiles` | List settings profiles. |
| `ddcmux settings capture <profile> <monitor\|--all> <setting> [setting...]` | Save current values to a settings profile. |
| `ddcmux settings apply <profile> <monitor\|--all>` | Apply a settings profile. |
| `ddcmux settings delete <profile>` | Delete a settings profile. |
| `ddcmux settings export <monitor\|--all> <path>` | Save a snapshot file. |
| `ddcmux settings diff <monitor\|--all> <path>` | Compare a snapshot with current values. |
| `ddcmux settings import <monitor\|--all> <path> [--include-input]` | Apply a snapshot. |
| `ddcmux power <on\|off\|toggle> <monitor\|--all>` | Turn monitors off. Turning them [back on](#power) is not supported yet. |
| `ddcmux identify <monitor\|--all> [--seconds <1-30>]` | Show which physical monitor is which. |

### Options

| Option | Effect |
|---|---|
| `--verify` | Confirm each write and retry if needed. This is the default. |
| `--no-verify` | Write without confirming. Fastest, but still reports a write the monitor did not acknowledge. |
| `--json` | Print machine-readable output where supported. |
| `--all` | Target every configured monitor, or every connected one for `identify`. Accepted by `settings`, `power`, and `identify`. |
| `-h`, `--help`, `help` | Print the built-in command reference. |

`--verify` and `--no-verify` cannot be combined. They apply to the switching commands, `reconcile`, `set`,
`power on`, `power toggle`, and `settings adjust`, `cycle`, `apply`, and `import`. Other commands reject
both.

## Guided setup

Run `ddcmux setup` the first time and whenever your monitor connections change. The wizard:

1. Finds the connected monitors, reads the inputs each one offers, and detects the one in use.
2. Asks for this computer's source name.
3. Highlights one monitor at a time with an orange overlay and suggests an alias based on position, such
   as `TopLeft`, `TopRight`, or `Main`.
4. Asks which source is on each input. Choose `(nothing connected)` only for an input you know is
   unused. A source can be on one input per monitor, so choosing it for a second input clears the first,
   and setup asks about that input again.

The optional **Test an input** action switches one monitor at a time and always tries to switch it back.

Running setup again merges your answers into the existing configuration. Monitors that are off keep
their saved settings and alias. If you moved this computer to another input, setup asks what is on the old
one. Cancelling changes nothing. Allow several minutes, because reading a monitor's capabilities is slow.
Setup asks questions, so it needs an interactive terminal and has no `--json` form.

Then check the result:

```text
> ddcmux doctor
╭──────────┬────────┬────────────────────────────────────────────────────╮
│ Subject  │ Status │ Detail                                             │
├──────────┼────────┼────────────────────────────────────────────────────┤
│ Main     │ ok     │ Odyssey G95NC [serial DEMO000001] on \\.\DISPLAY19 │
│ TopLeft  │ ok     │ Q27G2G4 [serial 1002] on \\.\DISPLAY17             │
│ TopRight │ ok     │ Q27G2G4 [serial 1001] on \\.\DISPLAY18             │
╰──────────┴────────┴────────────────────────────────────────────────────╯
No problems found.
```

## Switching inputs

```text
> ddcmux profiles
╭───────┬─────────┬──────────┬─────────╮
│ Order │ Profile │ Monitors │ Desired │
├───────┼─────────┼──────────┼─────────┤
│ 1     │ Home    │ 3 of 3   │ yes     │
│ 2     │ Work    │ 3 of 3   │         │
╰───────┴─────────┴──────────┴─────────╯
Bare 'ddcmux' advances through this order and wraps. It skips a profile that no
connected monitor has.

> ddcmux switch Work
╭──────────┬─────┬────────┬─────────╮
│ Monitor  │ VCP │ Target │ Result  │
├──────────┼─────┼────────┼─────────┤
│ Main     │ 60  │ 17     │ applied │
│ TopLeft  │ 60  │ 18     │ applied │
│ TopRight │ 60  │ 18     │ applied │
╰──────────┴─────┴────────┴─────────╯
```

Quote names that contain spaces: `ddcmux profile "Work laptop"`.

> **Warning:** once sources are configured, bare `ddcmux.exe` switches your monitors, including when you
> double-click it in Explorer. Without a saved configuration it starts setup instead.

Once your monitors show another computer, this one may not be able to reach them to switch back. Run
`ddcmux` on both computers, or use the monitor's own input button.

## Direct settings

```text
ddcmux settings inspect <monitor|--all>
ddcmux settings adjust <monitor|--all> <setting> <delta>
ddcmux settings cycle <monitor|--all> <setting> <value> <value> [value...]
```

Each command needs one configured alias or `--all`. `<setting>` is a friendly catalog name, not a code:

| Setting | VCP code | Can be changed |
|---|---:|---|
| `brightness` | `10` | Yes |
| `contrast` | `12` | No, inspect-only |
| `color-preset` | `14` | No, inspect-only |
| `red-gain` | `16` | No, inspect-only |
| `green-gain` | `18` | No, inspect-only |
| `blue-gain` | `1A` | No, inspect-only |
| `input-select` | `60` | Use `ddcmux switch` |
| `volume` | `62` | No, inspect-only |
| `mute` | `8D` | No, inspect-only |
| `power` | `D6` | Use `ddcmux power` |

Inspect-only settings stay that way until they have been tested on real monitors.

```text
> ddcmux settings adjust TopLeft brightness -10
Monitor   Setting     Before  Target  Maximum  Outcome  Detail
TopLeft   brightness  90      80      100      Applied  -

> ddcmux settings cycle TopLeft brightness 30 60 90
Monitor   Setting     Before  Target  Maximum  Outcome  Detail
TopLeft   brightness  85      30      100      Applied  -
```

The actual output is tab-separated. `adjust` stops at the ends of the monitor's range. `cycle` moves to
the next value in the order you give, and needs at least two different whole numbers.

`inspect` reads every setting in the table except `power`, and returns exit code `1` if the monitor does not answer one of
them, which is normal for a monitor that lacks that control.

## Settings profiles

```text
ddcmux settings profiles
ddcmux settings capture <profile> <monitor|--all> <setting> [setting...]
ddcmux settings apply <profile> <monitor|--all>
ddcmux settings delete <profile>
```

Only changeable settings can be captured, so today that means brightness. For example, set a
comfortable evening brightness, save it, and return to it later:

```powershell
ddcmux settings capture Night --all brightness
ddcmux settings apply Night --all
```

Capture is all or nothing: if one value cannot be read, nothing is saved. A settings profile never
contains input or power, and applying one never changes an input profile. `apply --all` covers only the
monitors saved in that profile.

## Snapshots

```text
ddcmux settings export <monitor|--all> <path>
ddcmux settings diff <monitor|--all> <path>
ddcmux settings import <monitor|--all> <path> [--include-input]
```

Export and diff never change a monitor. Export replaces an existing file without asking. In diff output,
`Applied` marks a value that import would change. This example is shortened:

```text
> ddcmux settings export TopLeft desk.json
Saved settings snapshot to 'C:\desk\desk.json'.
...
> ddcmux settings diff TopLeft desk.json
Monitor   Setting     Current  Target  Maximum  Outcome         Detail
TopLeft   brightness  23       30      100      Applied         -
TopLeft   contrast    50       50      100      AlreadyCorrect  -
```

Import:

- checks the whole file before changing anything
- matches monitors by EDID serial, never by alias or model
- needs the monitors you select to be exactly those in the file
- leaves inputs alone unless you add `--include-input`
- does not modify `config.json`

> **Expect exit code `1` from import for now.** Export saves every readable setting, but only
> brightness can be written back. The others are reported as `Unsupported`, which counts as a partial
> result even when brightness was restored.

A file in snapshot v1 format looks like this:

```json
{
  "schemaVersion": 1,
  "exportedAtUtc": "2026-07-31T12:34:56+00:00",
  "monitors": [
    {
      "alias": "TopLeft",
      "edidSerial": "1002",
      "model": "Q27G2G4",
      "settings": [
        {
          "name": "brightness",
          "vcp": "10",
          "value": 30,
          "maximum": 100,
          "importPolicy": "Default"
        }
      ]
    }
  ]
}
```

Snapshots contain monitor serials, so remove those before sharing one. Power is never included.

## Power

```text
ddcmux power <on|off|toggle> <monitor|--all>
```

`off` uses a recoverable power state (`D6 = 4`). It can cut the monitor's control channel immediately,
so the write is acknowledged but cannot be read-back verified.

> **`ddcmux` cannot turn a monitor back on yet.** `power on` always reports `Unsupported` with exit code
> `1`, and `power toggle` can only turn monitors off. Use the monitor's power button. This will change only
> once power-on has been tested on real monitors.

> **Warning:** `ddcmux set <monitor> D6 5` is a hazardous raw escape hatch, not a normal way to turn a
> monitor off. It can leave the monitor unreachable until physical power cycling restores it.

## Identification

```text
ddcmux identify <monitor|--all> [--seconds <1-30>]
```

This shows a label on the chosen monitor. The default duration is three seconds. Before setup, you can
use an EDID serial from `ddcmux list` in place of an alias. If a label cannot be shown, `ddcmux` briefly
changes the monitor's brightness and restores it.

## Raw VCP access

`ddcmux get` and `ddcmux set` reach any code your monitor supports. **Codes are hexadecimal and values are
decimal.**

```text
> ddcmux get TopLeft 10
90

> ddcmux set TopLeft 10 70
╭─────────┬─────┬────────┬─────────╮
│ Monitor │ VCP │ Target │ Result  │
├─────────┼─────┼────────┼─────────┤
│ TopLeft │ 10  │ 70     │ applied │
╰─────────┴─────┴────────┴─────────╯
```

`<monitor>` can be an alias, an EDID serial, a current `\\.\DISPLAYn` name, or a model name that matches
only one monitor. `ddcmux set` does not limit you to safe values.

Common values for input select, code `60`. Some monitors use others:

| Value | Input | Value | Input |
|---:|---|---:|---|
| `1` | VGA 1 | `15` | DisplayPort 1 |
| `3` | DVI 1 | `16` | DisplayPort 2 |
| `4` | DVI 2 | `17` | HDMI 1 |
| | | `18` | HDMI 2 |

## JSON output

With `--json`, a command writes one JSON document to standard output and diagnostics to standard error.
Each command has its own format. Use JSON in scripts, because the text output can change.

```powershell
ddcmux status --json
```

Formatted for reading, with one monitor shown:

```json
{
  "desiredSource": "Home",
  "monitors": [
    {
      "alias": "TopLeft",
      "model": "Q27G2G4",
      "value": 17,
      "source": "Home",
      "reachable": true
    }
  ]
}
```

This PowerShell example lists any monitor that is not showing the source you last asked for:

```powershell
$status = ddcmux status --json | ConvertFrom-Json
$status.monitors | Where-Object source -ne $status.desiredSource
```

Switching commands and `set` return `anyFailed` and a `results` list. `settings` and `power` changes add
more fields, such as the value before the change:

```json
{
  "anyFailed": false,
  "results": [
    { "alias": "TopLeft", "vcp": "60", "target": 18, "outcome": "Applied", "detail": null }
  ]
}
```

## Automation

### Stream Deck buttons

For a **cycle** button, point Stream Deck's Open action at `ddcmux.exe` with no arguments.

For a **named profile** button, generate a launcher, because Open cannot pass arguments:

```powershell
./scripts/New-DdcMuxProfileLauncher.ps1 -DdcMuxPath ./release/ddcmux.exe
```

This writes `%APPDATA%\DdcMux\Launchers\ddcmux-<profile>.cmd` for each input profile. Use
`-ProfileName Work` for just one, `-Verify` to request verification explicitly, and `-OutputPath` to
write elsewhere. Regenerate the launchers if `ddcmux.exe` moves; an outdated one fails without a visible
message.

For any other command, such as a **toggle** button, write a small batch file yourself. Save this as
`ddcmux-toggle.cmd`, with your own path and source names, and point Open at it:

```bat
@echo off
"%LOCALAPPDATA%\Programs\ddcmux\ddcmux.exe" toggle "Work" "Home"
exit /b %ERRORLEVEL%
```

### Reconcile after wake or unlock

This registers a scheduled task that runs `ddcmux reconcile` when Windows resumes or is unlocked. It
corrects monitors that were off during a switch or woke on the wrong input:

```powershell
./scripts/Register-DdcMuxResumeTask.ps1 -DdcMuxPath ./release/ddcmux.exe
```

The task runs as you, without administrator rights. If policy blocks registration, run the script from
an Administrator PowerShell. Test the task, or remove it:

```powershell
Start-ScheduledTask -TaskName 'ddcmux reconcile on resume'
Unregister-ScheduledTask -TaskName 'ddcmux reconcile on resume'
```

## Configuration

`ddcmux` stores its files in `%APPDATA%\DdcMux`:

| File | Contents |
|---|---|
| `config.json` | Sources, monitors, and settings profiles, in schema v4. |
| `config.v3.bak` | A one-time backup made when an older schema v3 file is upgraded. |
| `ddcmux.log` | Failed switches, settings changes, and power changes. Kept to 64 KB, and created only after a failure. |
| `Launchers\` | Generated Stream Deck launchers. |

A complete configuration for two sources, three monitors, and one settings profile:

```json
{
  "schemaVersion": 4,
  "sources": ["Home", "Work"],
  "desiredSource": "Home",
  "monitors": [
    {
      "alias": "Main",
      "edidSerial": "DEMO000001",
      "model": "Odyssey G95NC",
      "uid": 256,
      "inputs": [
        { "value": 15, "label": "Home" },
        { "value": 17, "label": "Work" }
      ]
    },
    {
      "alias": "TopLeft",
      "edidSerial": "1002",
      "model": "Q27G2G4",
      "uid": 268,
      "inputs": [
        { "value": 17, "label": "Home" },
        { "value": 18, "label": "Work" },
        { "value": 15, "label": null }
      ]
    },
    {
      "alias": "TopRight",
      "edidSerial": "1001",
      "model": "Q27G2G4",
      "uid": 264,
      "inputs": [
        { "value": 15, "label": "Home" },
        { "value": 18, "label": "Work" }
      ]
    }
  ],
  "settingsProfiles": [
    {
      "name": "Night",
      "monitors": [
        {
          "edidSerial": "1002",
          "settings": [{ "name": "brightness", "value": 30 }]
        }
      ]
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `sources` | Source names, in the order bare `ddcmux` cycles through them. To remove one, delete it here. |
| `desiredSource` | The last source requested. `ddcmux reconcile` reapplies it. |
| `alias` | Your name for the monitor. |
| `edidSerial` | How the monitor is recognized. Never use a `\\.\DISPLAYn` name, because Windows renumbers those. |
| `uid` | The Windows port number, for information only. |
| `inputs` | Each input's decimal value and the source connected to it. A `null` label means nothing is connected. |
| `settingsProfiles` | Saved settings, by monitor serial. |

### Use a different configuration file

To experiment without touching your real configuration, set both `DDCMUX_CONFIG_PATH` and
`DDCMUX_LEGACY_CONFIG_PATH`. They must be different files on a local drive, outside `%APPDATA%`, and share a
parent folder:

```powershell
$env:DDCMUX_CONFIG_PATH = 'C:\ddcmux-test\config.json'
$env:DDCMUX_LEGACY_CONFIG_PATH = 'C:\ddcmux-test\legacy.json'
ddcmux setup
```

This changes only where the configuration is stored. Commands still control your real monitors, and
failures are still logged to `%APPDATA%\DdcMux\ddcmux.log`.

### Move from the PowerShell version

If `%APPDATA%\ControlMyMonitorWrapper\config.json` exists and there is no `ddcmux` configuration, `ddcmux`
converts it on first use and leaves the old file untouched. Only input settings are converted, with a
warning about anything left out. `power`, `identify`, and the snapshot commands do not convert it, so run
`ddcmux profiles` first.

The `legacy/` directory is retained historical material and is not a supported entry point.

## Exit codes

| Code | Meaning |
|---:|---|
| `0` | Success. When switching, warnings such as `no live source` or `not connected` do not by themselves cause a failure. |
| `1` | Partial: at least one monitor operation failed, a `settings` or `power` target was not connected, the desired source could not be saved, or another `ddcmux` was using the monitors. |
| `2` | Configuration or usage error, such as an unknown source or alias, a problem found by `doctor`, or a cancelled setup. |
| `3` | No monitors were detected, or none of the ones you chose. |

PowerShell stores the code in `$LASTEXITCODE`.

## Troubleshooting

Start with `ddcmux doctor`, which checks the configuration, and `ddcmux selftest`, which checks that each
monitor responds. The self-test changes only brightness, then restores it.

### A monitor does not respond

Turn on **DDC/CI** in the monitor's on-screen menu. If that does not help, connect it directly, because
some docks, KVM switches, and adapters block DDC/CI.

### `no live source`

The monitor accepted the input, then switched back because nothing is sending a picture there. Check
that the other computer is awake, the cable is connected, and the input mapping is right.

### `not connected`

The monitor is off or Windows no longer sees it. Turn it on and run `ddcmux reconcile`.

### Several monitors report the same EDID serial

Some models report no serial (shown as `0`) or the same one on every unit. `ddcmux` cannot tell those
apart. While they are connected, `setup`, `settings`, and `power` stop with an error. With an existing
configuration, switching leaves those monitors unchanged, reports a failure instead of guessing, and still
switches the others. `ddcmux get` and `ddcmux set` can address one of them by its current `\\.\DISPLAYn`
name.

### A monitor is unreachable after switching

Use its own buttons to return to an input that has a picture.

### `Another ddcmux instance is using the monitors`

Only one `ddcmux` can use the monitors at a time. Wait a moment and try again.

## Scope and limits

`ddcmux` runs once and exits. It has no daemon, Windows service, tray icon, global hotkey, MCP server, or
HTTP API. It also has no scenes, does not reapply settings after wake, and never applies a snapshot to
a different monitor.

Not every command has been tested on real monitors. See [Hardware support](hardware-support.md).
