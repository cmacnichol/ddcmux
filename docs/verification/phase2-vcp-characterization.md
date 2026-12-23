# Phase 2 VCP characterization evidence

> **Historical record** from 2026-08-01, kept for the opt-in test contract and per-code status. For
> current hardware support, see [Hardware support](../hardware-support.md). The tool was then named
> `cmm`. The opt-in command below uses the current names. Commands recorded as evidence are shown as
> they were run, and the old `CMM_*` variables no longer do anything.

## Status

Real-hardware characterization: **not verified**.

**Current release decision (2026-08-01): hardware testing is deferred.** This matrix records
non-execution and does not authorize a future live-panel command. Any resumption needs a new exact
approval for the monitor/serial, command, setting or value where applicable, recovery procedure,
and operator-present window.

Historical Foundation status: no approved rig command was run for that task. Its automated tests
and environment-skipped characterization test are safety-harness evidence only; they are not
real-panel characterization and do not enable any catalog entry.

## Phase 2 hardware verification matrix

**Current Phase 2 hardware status: not verified.** No command in this matrix was run for the
Phase 2 release. There is no fresh, exact approval that binds a monitor/serial, command,
setting or value where applicable, recovery procedure, and operator-present time window. The
entries below distinguish a missing approved rig for read-only hardware operations from the
additional approval required before a mutation.

| Surface | Commands or code | Status | Evidence limit / reason not run |
|---|---|---|---|
| Direct-setting inspection | `settings inspect <monitor|--all>` | **not run; not verified** | Reads/enumerates a live panel. No approved rig or exact monitor target was supplied. |
| Direct-setting adjustment | `settings adjust <monitor|--all> <setting> <delta>` | **not run; not verified** | Mutates a panel; requires fresh approval for the exact setting/value and recovery procedure. |
| Direct-setting cycle | `settings cycle <monitor|--all> <setting> <value> [value...]` | **not run; not verified** | Mutates a panel; caller-provided values require exact approval and restoration evidence. |
| Settings-profile list | `settings profiles` | **not run; not a hardware-verification target** | Configuration-only command. It was not run because this task performs no live-configuration smoke. |
| Settings-profile capture | `settings capture <profile> <monitor|--all> <setting> [setting...]` | **not run; not verified** | Reads live values and changes local configuration; no approved rig/configuration target was supplied. |
| Settings-profile apply | `settings apply <profile> <monitor|--all>` | **not run; not verified** | Applies panel writes; requires exact setting/value approval and recovery procedure. |
| Settings-profile delete | `settings delete <profile>` | **not run; not a hardware-verification target** | Configuration-only command. It was not run because this task performs no live-configuration smoke. |
| Snapshot export | `settings export <monitor|--all> <path>` | **not run; not verified** | Reads/enumerates a live panel; no approved rig or serial binding was supplied. |
| Snapshot diff | `settings diff <monitor|--all> <path>` | **not run; not verified** | Reads/enumerates a live panel; no approved rig or serial binding was supplied. |
| Snapshot import | `settings import <monitor|--all> <path> [--include-input]` | **not run; not verified** | Applies settings and optionally input writes; requires fresh exact approval and recovery procedure. |
| Managed power | `power on`, `power off`, `power toggle` (VCP `0xD6`) | **not run; not verified** | Each action is a separate hazardous approval class. No command was approved; raw `D6 5` remains prohibited. |
| Identification | `identify <monitor|--all> [--seconds <1-30>]` | **not run; not verified** | Overlay may fall back to temporary brightness flashing. No approved rig or restoration observation was supplied. |

### Catalog-code status for Phase 2

| Friendly name | Code | Current hardware status |
|---|---:|---|
| brightness | `0x10` | **not run; not verified for Phase 2.** Existing Phase 1 enablement is historical evidence, not a new Phase 2 characterization. |
| contrast | `0x12` | **not run; not verified** |
| color-preset | `0x14` | **not run; not verified** |
| red-gain | `0x16` | **not run; not verified** |
| green-gain | `0x18` | **not run; not verified** |
| blue-gain | `0x1A` | **not run; not verified** |
| input-select | `0x60` | **not run; not verified** for settings/snapshot use; this characterization harness prohibits it. |
| volume | `0x62` | **not run; not verified** |
| mute | `0x8D` | **not run; not verified** |
| power | `0xD6` | **not run; not verified**; the characterization harness prohibits it. |

No Phase 2 hardware result changes `WriteEnabled`, an allowed operation, or a settle-policy
catalog entry. The matrix is evidence of non-execution, not an approval template.

## Opt-in command contract

The harness requires all four values below. `DDCMUX_RUN_HARDWARE_TESTS` is the explicit hardware-test
opt-in. The other values bind one invocation to one EDID serial, one friendly catalog setting, and
one caller-chosen alternate value.

```powershell
$env:DDCMUX_RUN_HARDWARE_TESTS = '1'
$env:DDCMUX_VCP_CHARACTERIZATION_SERIAL = '<exact EDID serial>'
$env:DDCMUX_VCP_CHARACTERIZATION_SETTING = '<friendly catalog name>'
$env:DDCMUX_VCP_CHARACTERIZATION_ALTERNATE = '<known-safe unsigned decimal value>'
dotnet test tests/DdcMux.Hardware.Tests/DdcMux.Hardware.Tests.csproj --filter 'FullyQualifiedName~VcpCharacterizationTests.CharacterizesTheExplicitlyApprovedUserSetting' --logger 'console;verbosity=detailed'
```

This command is a template and was **not executed**. A future operator must obtain approval for
the exact monitor, setting, alternate, and recovery procedure before supplying these values.
Power, input-select, already-enabled settings, unknown names, missing or invalid alternates,
same-as-original alternates, and alternates above a reported non-zero maximum are rejected before
the characterization cycles. The harness never edits `VcpSettingCatalog`.

## Automated harness evidence

Executed without any hardware opt-in variables:

```powershell
dotnet test tests/Cmm.Hardware.Tests/Cmm.Hardware.Tests.csproj --filter "FullyQualifiedName~VcpCharacterization" --no-restore --logger "console;verbosity=normal"
```

Result: 12 passed, 1 skipped. The skipped test reported:
`Set CMM_RUN_HARDWARE_TESTS=1 only for an approved hardware-test run.`

The passing tests use fake `IMonitorHardware` implementations. They prove the three-cycle flow,
per-cycle restoration checks, unconditional final restoration attempt, manual-recovery warning,
argument guards, and `ceil100(max(300 ms, 2.2 * worst))` calculation. They do not prove any
monitor's VCP behavior.

## Rig results

| Evidence | Result |
|---|---|
| Monitor models | not verified; no rig run |
| Redacted serials | not verified; no serial supplied |
| Original/current/maximum | not verified |
| Alternate values | not verified |
| Three-cycle timings | not verified |
| Per-cycle restoration | not verified |
| Final restoration | not verified |
| Derived settle policy | not verified |
| Manual recovery performed | not applicable; no mutation occurred |

## Catalog codes not run

| Friendly name | Code | Hardware status |
|---|---:|---|
| brightness | `0x10` | not run; already enabled from prior Phase 1 evidence |
| contrast | `0x12` | not verified |
| color-preset | `0x14` | not verified |
| red-gain | `0x16` | not verified |
| green-gain | `0x18` | not verified |
| blue-gain | `0x1A` | not verified |
| input-select | `0x60` | prohibited by this harness; not run |
| volume | `0x62` | not verified |
| mute | `0x8D` | not verified |
| power | `0xD6` | prohibited by this harness; not run |

No `WriteEnabled`, allowed-operation, or settle-policy catalog metadata changed as a result of
this task.

## Historical Foundation closeout (artifact evidence only)

The following results are retained as historical Foundation evidence. They predate the current
Phase 2 CLI and must not be read as a claim about the current source tree, help text, test counts,
or release binary. Current automated-build evidence is in
[phase2-release.md](phase2-release.md); current physical-hardware status remains the matrix above.

The unfiltered `dotnet test cmm.sln` command was **not run** because three pre-existing tests can
mutate real-monitor brightness without the fresh exact monitor/value/recovery approval required
for this task:

- `Cmm.Hardware.Tests.DdcIntegrationTests.WritesBrightnessAndRestoresIt`
- `Cmm.Hardware.Tests.Win32MonitorHardwareTests.WritesBrightnessThroughTheSeamAndRestores`
- `Cmm.Hardware.Tests.OverlayTests.AnExercisableMonitorPerformsAndRestoresARealBrightnessFlash`

Those three tests have since been put behind the `DDCMUX_RUN_HARDWARE_TESTS=1` opt-in, so an unfiltered
run now skips them.

The approved safety-constrained full-suite command excluded only those three methods:

```powershell
dotnet test cmm.sln --filter "FullyQualifiedName!~Cmm.Hardware.Tests.DdcIntegrationTests.WritesBrightnessAndRestoresIt&FullyQualifiedName!~Cmm.Hardware.Tests.Win32MonitorHardwareTests.WritesBrightnessThroughTheSeamAndRestores&FullyQualifiedName!~Cmm.Hardware.Tests.OverlayTests.AnExercisableMonitorPerformsAndRestoresARealBrightnessFlash"
```

Result: Core 372 passed; Hardware 66 passed and 3 skipped; CLI 257 passed. The skipped hardware
characterization remains **not verified**, and this filtered suite is not real-hardware
characterization.

```powershell
dotnet publish src/Cmm.Cli -c Release
```

Result: exit 0; NativeAOT generated native code and published `release/cmm.exe`.

```powershell
.\release\cmm.exe --help
```

Historical result: exit 0. That Foundation artifact's help listed the Phase 1 commands (`switch`, input `profile`/`profiles`,
`toggle`, `status`, `reconcile`, `list`, `doctor`, `setup`, `selftest`, raw `get`/`set`) and contains
no `settings` command. This is not a statement about the current Phase 2 help output.

```powershell
rg -n "SettingsProfile|settingsProfiles|VcpSettingCatalog" src/Cmm.Core/Switching src/Cmm.Cli/Commands
```

Result: no matches; the Phase 1 switching and CLI command paths have no settings-profile/catalog
dependency.

The historical Foundation evidence intentionally does not claim the later warm-latency comparison
gate.
