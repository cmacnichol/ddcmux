# Native Settings and VCP Commands Design

**Date:** 2026-07-31
**Status:** Approved; implementation not started
**Scope:** Phase 2 of `docs/specs/2026-07-31-native-input-profiles-and-powershell-boundary.md`

## 1. Outcome

Phase 2 moves supported non-input monitor operations from the historical PowerShell module into
`cmm.exe`. Users can inspect and adjust a conservative set of monitor settings, capture and apply
settings profiles, export and restore serial-bound snapshots, control recoverable monitor power,
and identify monitors outside setup.

Input switching remains the primary fast path. Input profiles and settings profiles are separate
features: no input command reads, applies, or composes a settings profile. Phase 2 adds no
PowerShell module and no second configuration authority.

## 2. Product decisions

| Decision | Choice |
|---|---|
| Phase scope | Design the entire Phase 2 surface, then implement it as independently reviewable slices. |
| Profile relationship | Input profiles and settings profiles are always separate. There are no combined scenes or implicit settings changes during input switching. |
| Settings granularity | A settings profile stores absolute values per monitor. Omitted monitors and settings remain unchanged. |
| Persistence | Settings profiles live at the top level of `%APPDATA%\Cmm\config.json`. |
| Persistent identity | Settings-profile monitor entries use EDID serial, never `\\.\DISPLAYn` or alias. |
| Curated surface | Managed commands accept friendly names from a fixed safe catalog. Raw `get` and `set` remain the arbitrary-VCP escape hatch. |
| Uncharacterized writes | Fail closed. A catalog entry can be inspected while managed writes remain disabled until its settle behavior is measured and approved. |
| Power | Managed power exposes VCP `D6` values `1` (on) and `4` (recoverable off) only. Value `5` is documented but not exposed. |
| Targeting | Every operation requires a monitor target or an explicit `--all`. |
| Import | Snapshot import applies settings only and never changes `config.json`. |
| Power-off verification | Acknowledged power-off is reported as `AcknowledgedUnverifiable` because the command can remove its own read-back channel. |
| Managed operands | Managed settings commands accept friendly catalog names only. |
| Value cycles | Ordered cycle values are command arguments, not persisted configuration. |
| PowerShell | No thin PowerShell module ships in Phase 2. |
| JSON | Each command has a source-generated, command-specific JSON response and reuses shared result-row records. |
| Identification duration | Identification is bounded: three seconds by default, configurable from one through thirty seconds. |
| Profile authoring | Users capture explicitly selected live settings. Phase 2 does not add a general configuration editor. |

## 3. Architecture

### 3.1 Command layer

New `Cmm.Cli` commands own argument validation and human/JSON presentation. They do not own
monitor identity, hardware safety, retry policy, configuration locking, or snapshot rules.

### 3.2 Built-in setting catalog

`Cmm.Core` gains one immutable setting catalog. Every entry contains:

- canonical friendly name;
- VCP code;
- value kind (`Continuous`, `Discrete`, or `Special`);
- allowed managed operations;
- snapshot import policy;
- safety classification;
- write-enabled state; and
- an approved settle policy when writes are enabled.

The catalog is code, not user configuration. Phase 2 does not allow catalog extensions. This
keeps validation, JSON naming, help text, and safety policy consistent. Arbitrary experiments
remain available through raw `cmm get` and `cmm set`.

### 3.3 Generic VCP execution kernel

The monitor refresh, write, verification, retry, and classification machinery in
`SwitchExecutor` becomes a generic execution kernel:

```csharp
public sealed record PlannedVcpWrite(
    string Alias,
    MonitorIdentity Identity,
    string GdiName,
    string? Setting,
    byte Code,
    uint Target,
    uint? CurrentValue,
    VerificationPolicy Verification);

public sealed record VcpWritePlan(
    string Operation,
    IReadOnlyList<PlannedVcpWrite> Writes,
    IReadOnlyList<VcpOperationResult> PreflightResults);

public sealed record VcpExecutionOptions(
    bool Verify = true,
    bool SkipUnchanged = false,
    int RetryCount = 1);

public sealed class VcpExecutor(IMonitorHardware hardware)
{
    public VcpOperationReport Execute(VcpWritePlan plan, VcpExecutionOptions options);
}
```

`SwitchExecutor` remains the input-specific public facade. It translates `SwitchPlan` to the
generic plan, delegates execution, and maps the generic report back to the existing
`SwitchReport`. Existing input command APIs, human output, JSON, failure logging, exit codes,
retry behavior, and `NoSourceOnTarget` classification remain unchanged.

The extraction is a behavior-preserving refactor. It does not require input commands to load a
catalog entry from configuration or enumerate settings profiles. Static settle metadata for VCP
`60` remains available without settings-profile access.

### 3.4 Phase 2 services

Focused core services build plans or read models:

- `SettingsInspector` performs curated batched reads.
- `SettingsAdjustmentPlanner` plans clamped relative adjustments and explicit value cycles.
- `SettingsProfileService` validates, captures, lists, applies, and deletes settings profiles.
- `SettingsSnapshotService` exports snapshots, computes diffs, and plans apply-only imports.
- `PowerPlanner` implements recoverable on, off, and toggle semantics.
- `IdentificationService` coordinates the existing overlay and brightness fallback for a bounded
  duration.

Each unit depends on narrow core interfaces rather than `Program` or console state.

### 3.5 Existing infrastructure

- `IMonitorHardware` remains the only hardware boundary.
- Monitors are re-enumerated and resolved by EDID serial for each operation.
- DDC/CI remains sequential; it is never parallelized.
- `HardwareLock` (`Global\cmm-ddc-access`) serializes DDC/CI across processes and sessions.
- `ConfigFileLock` and `ConfigStore` remain the only configuration write path.
- `IMonitorIdentifier`, `Win32Identifier`, and `BrightnessFlashIdentifier` remain the
  identification implementation.
- JSON remains source-generated through `CliJsonContext` for NativeAOT.

## 4. Safe setting catalog

The initial catalog is:

| Friendly name | VCP | Kind | Inspect | Adjust | Cycle | Profile | Snapshot | Special policy |
|---|---:|---|---:|---:|---:|---:|---:|---|
| `brightness` | `10` | Continuous | Yes | Yes | Yes | Yes | Yes | Existing measured 300 ms settle window |
| `contrast` | `12` | Continuous | Yes | After characterization | After characterization | After characterization | Yes | Managed writes fail closed until characterized |
| `color-preset` | `14` | Discrete | Yes | No | After characterization | After characterization | Yes | Only explicit values; no inferred enumeration |
| `red-gain` | `16` | Continuous | Yes | After characterization | After characterization | After characterization | Yes | Managed writes fail closed until characterized |
| `green-gain` | `18` | Continuous | Yes | After characterization | After characterization | After characterization | Yes | Managed writes fail closed until characterized |
| `blue-gain` | `1A` | Continuous | Yes | After characterization | After characterization | After characterization | Yes | Managed writes fail closed until characterized |
| `input-select` | `60` | Special | Yes | No | No | No | Yes | Import requires `--include-input`; existing 2000 ms settle window |
| `volume` | `62` | Continuous | Yes | After characterization | After characterization | After characterization | Yes | Managed writes fail closed until characterized |
| `mute` | `8D` | Discrete | Yes | No | After characterization | After characterization | Yes | Only explicit values; no inferred enumeration |
| `power` | `D6` | Special | No | No | No | No | No | Dedicated `power` command; values `1` and `4` only |

“After characterization” is a concrete disabled state, not a deferred promise. The
catalog entry ships readable but with managed write operations disabled until the hardware
characterization gate in section 13 has produced evidence and the entry is deliberately changed
to write-enabled with its measured settle policy.

Snapshots may contain readable safe settings even when managed writes are disabled. Import
reports such entries as `Unsupported` and does not write them. Settings-profile capture rejects
settings whose profile operation is not write-enabled, preventing creation of a profile that the
managed surface cannot apply.

## 5. Configuration schema and migration

### 5.1 Schema version 4

`config.json` advances from schema version 3 to version 4:

```json
{
  "schemaVersion": 4,
  "sources": [
    "Home",
    "Work"
  ],
  "desiredSource": "Home",
  "monitors": [
    {
      "alias": "Main",
      "edidSerial": "DEMO000001",
      "model": "Odyssey G95NC",
      "uid": 268,
      "inputs": [
        {
          "value": 15,
          "label": "Home"
        }
      ]
    }
  ],
  "settingsProfiles": [
    {
      "name": "Evening",
      "monitors": [
        {
          "edidSerial": "DEMO000001",
          "settings": [
            {
              "name": "brightness",
              "value": 25
            },
            {
              "name": "contrast",
              "value": 60
            }
          ]
        }
      ]
    }
  ]
}
```

The corresponding configuration types are:

```csharp
public sealed class SettingsProfileConfig
{
    public string Name { get; set; } = "";
    public List<MonitorSettingsConfig> Monitors { get; set; } = [];
}

public sealed class MonitorSettingsConfig
{
    public string EdidSerial { get; set; } = "";
    public List<SettingValueConfig> Settings { get; set; } = [];
}

public sealed class SettingValueConfig
{
    public string Name { get; set; } = "";
    public uint Value { get; set; }
}
```

### 5.2 Validation

Configuration validation enforces:

- settings-profile names are non-empty and unique case-insensitively;
- each profile contains at least one monitor;
- monitor serials are non-empty, unique within the profile, and refer to an existing configured
  monitor;
- each monitor block contains at least one setting;
- setting names are canonical catalog names and unique within the monitor block;
- only settings with a write-enabled `Profile` operation may be stored;
- `input-select` and `power` are always forbidden in settings profiles; and
- values fit in `uint`; live maximum validation occurs when applying because maximum is hardware
  state.

Input-profile and settings-profile names occupy separate namespaces and may match. The command
namespace always makes the intended profile type explicit.

### 5.3 Migration

Schema version 3 loads as version 4 with an empty `SettingsProfiles` collection. Before the first
version-4 save, `ConfigStore` writes the exact original version-3 bytes once to
`%APPDATA%\Cmm\config.v3.bak`; an existing backup is never overwritten. The normal atomic replace
then writes version 4.

Any later configuration mutation, including a `desiredSource` update, may trigger that first
version-4 save. Migration changes only `schemaVersion` and adds an empty `settingsProfiles` array.
The `sources`, `desiredSource`, `monitors`, and `monitors[].inputs` projections remain structurally
and semantically unchanged.

There is still one configuration authority and one configuration file. The old schema-v2 store
under `%APPDATA%\ControlMyMonitorWrapper\` remains read-only migration input under the existing
rules.

### 5.4 Input-path isolation

The single-file decision does not permit settings-profile validity or size to become an input
switching dependency. `ConfigStore` therefore exposes two views over the same JSON document:

- the input view deserializes and validates `schemaVersion`, `sources`, `desiredSource`,
  `monitors`, and `monitors[].inputs`, while retaining `settingsProfiles` as an opaque
  `JsonElement`; and
- the full view deserializes and validates typed settings profiles for Phase 2 commands.

An input command never constructs `SettingsProfileConfig`, enumerates `settingsProfiles`, or calls
the setting catalog. When it persists `desiredSource`, the document-level save replaces that
property and copies the opaque settings-profile element through the same atomic save path.

Malformed JSON or an invalid shared input projection still blocks every command. A semantically
invalid settings profile blocks Phase 2 settings commands but does not block bare cycle, `switch`,
`profile`, `toggle`, `status`, or `reconcile`. Contract tests cover both a large settings-profile
collection and a syntactically valid but semantically invalid one.

## 6. Command surface

### 6.1 Settings inspection and direct changes

```text
cmm settings inspect <monitor|--all>
cmm settings adjust <monitor|--all> <setting> <delta>
cmm settings cycle <monitor|--all> <setting> <value> [value...]
```

- Exactly one monitor alias or `--all` is required.
- `--all` targets configured monitors. Unconfigured live monitors are not modified.
- `setting` is one canonical friendly catalog name.
- `delta` is a signed base-10 integer.
- Cycle values are unique unsigned base-10 integers in caller-supplied order.
- Adjustment and cycle accept `--verify` or `--no-verify`; the flags are mutually exclusive and
  verification is the default.
- Inspection rejects verification flags.

Adjustment reads current and maximum, adds the delta using checked arithmetic, and clamps the
result to `0..maximum`. An unreadable setting produces `Unreadable` and no write.

Cycle requires at least two values. If current exactly matches one value, the next value is chosen
with wraparound. If current is not in the list, the first value is chosen. A value above one
monitor's reported maximum produces `OutOfRange` for that monitor; other valid targets may proceed.

### 6.2 Settings profiles

```text
cmm settings profiles
cmm settings capture <profile> <monitor|--all> <setting> [setting...]
cmm settings apply <profile> <monitor|--all>
cmm settings delete <profile>
```

- `profiles` lists profile name, monitor count, and setting count.
- `capture` requires at least one unique profile-capable, write-enabled setting name.
- `capture --all` targets all configured monitors.
- Capture is atomic: every requested monitor and setting must be readable. Otherwise the
  configuration file remains byte-identical.
- Capturing an existing profile replaces only the selected monitor/setting values and preserves
  all unrelated entries.
- Capturing an unknown profile name creates it. Applying or deleting an unknown settings profile
  is a configuration error; a successful delete reports `Deleted = true`.
- Capture reads hardware under `HardwareLock`, releases it, then takes `ConfigFileLock`, reloads
  the newest configuration, validates the monitor serials again, merges the captured values, and
  saves atomically.
- `apply --all` means every monitor represented by that profile, not every configured monitor.
- Applying a specifically named monitor requires an entry for that serial; absence is a
  configuration error before writes.
- Apply accepts `--verify` or `--no-verify`; verification is the default.
- `delete` removes the whole settings profile, uses only `ConfigFileLock`, and rejects verification
  flags.

### 6.3 Snapshots

```text
cmm settings export <monitor|--all> <path>
cmm settings diff <monitor|--all> <path>
cmm settings import <monitor|--all> <path> [--include-input]
```

- Export and diff reject verification flags.
- Import accepts `--verify` or `--no-verify`; verification is the default.
- Export reads every inspectable safe-catalog entry and reports unreadable entries in command
  output. Only readable entries are written to the snapshot.
- Export includes readable `input-select` as guarded context.
- Diff validates the complete file, matches monitors by EDID serial, reads live values, and writes
  nothing.
- Import validates the complete file before any write. Unknown codes, duplicate entries, invalid
  values, unsupported snapshot versions, missing target serials, and serial mismatches are
  configuration errors.
- Import never retargets a snapshot block to another serial.
- Import skips `input-select` with outcome `Excluded` unless `--include-input` is present.
- Import never changes `config.json`.

### 6.4 Power

```text
cmm power <on|off|toggle> <monitor|--all>
```

- Exactly one monitor alias or explicit `--all` is required.
- `on` writes VCP `D6 = 1`.
- `off` writes VCP `D6 = 4`.
- `toggle` reads VCP `D6`; state `1` targets `4`, and every other readable state targets `1`.
- `on` and `toggle` accept `--verify` or `--no-verify`; verification is the default.
- `off` rejects both verification flags because its successful result is
  `AcknowledgedUnverifiable`.
- The managed command never emits value `5`.
- Active help and documentation explain that raw `cmm set <monitor> D6 5` may leave a panel
  unreachable until physical power cycling. It is documented as a raw hazardous escape hatch,
  not as a recommended command.

### 6.5 Identification

```text
cmm identify <monitor|--all> [--seconds <1-30>]
```

- The default duration is three seconds.
- `--all` identifies freshly enumerated connected monitors sequentially.
- A single target accepts a configured alias or an EDID serial, so identification works before
  setup.
- The overlay path does not acquire `HardwareLock`.
- If no desktop bounds exist, the brightness fallback acquires `HardwareLock` only for its
  read/change/restore sequence and verifies restoration.
- Identification rejects verification flags.

## 7. Batched inspection

`IMonitorHardware` gains:

```csharp
IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes);
```

The production implementation opens the physical-monitor handle once, reads the requested codes
sequentially in the supplied order, and closes the handle in `finally`. It returns one
`VcpReading` per requested code, including failed readings, in the same order. `FakeHardware`
records the batch and returns programmable readings.

Inspection, capture, export, and diff use `ReadMany`. Direct single-setting adjustment, cycle,
toggle, and verification continue to use `Read`. No path scans all 256 VCP codes and no DDC path
parallelizes reads.

## 8. Execution and outcome semantics

The generic public outcomes are:

```csharp
public enum VcpOperationOutcome
{
    AlreadyCorrect,
    Applied,
    Recovered,
    AcknowledgedUnverifiable,
    Failed,
    Absent,
    Unreadable,
    Unsupported,
    OutOfRange,
    Collision,
    Excluded
}
```

The shared result is:

```csharp
public sealed record VcpOperationResult(
    string Alias,
    string EdidSerial,
    string? Setting,
    byte Code,
    uint? Before,
    uint? Target,
    uint? Maximum,
    VcpOperationOutcome Outcome,
    string? Detail);
```

Semantics:

- `AlreadyCorrect`: a requested skip-unchanged operation read the target value before writing.
- `Applied`: the write was acknowledged and either verification was disabled or verification
  observed a stable target value.
- `Recovered`: the first verified write failed, a retry was issued, and the stable target was then
  observed.
- `AcknowledgedUnverifiable`: the write was acknowledged under an explicit
  acknowledgement-only policy. Phase 2 uses this only for power-off.
- `Failed`: a write was rejected, verification exhausted its budget, a verified target reverted,
  or restoration failed.
- `Absent`: the configured serial was not present in the fresh enumeration.
- `Unreadable`: a prerequisite current/maximum read failed.
- `Unsupported`: the catalog permits inspection but managed writing is disabled, or the panel
  does not support the operation.
- `OutOfRange`: an explicit value is above the live reported maximum.
- `Collision`: two requested aliases resolved to the same EDID serial and VCP code; the first
  claim wins and later claims are not written.
- `Excluded`: a valid snapshot entry was deliberately not applied, currently only input select
  without `--include-input`.

Internally, the executor continues to track “target observed and then reverted.” `SwitchExecutor`
maps that state to its existing `NoSourceOnTarget`; generic settings operations expose it as
`Failed` with a precise detail string.

All requested targets are resolved and preflighted before the executor begins writes. Errors
discoverable without hardware are reported before `HardwareLock` acquisition. Monitor-specific
hardware outcomes can produce a partial report while other valid targets proceed.

## 9. Snapshot format

Settings snapshots use their own schema version, independent of `config.json`:

```json
{
  "schemaVersion": 1,
  "exportedAtUtc": "2026-07-31T12:00:00Z",
  "monitors": [
    {
      "alias": "Main",
      "edidSerial": "DEMO000001",
      "model": "Odyssey G95NC",
      "settings": [
        {
          "name": "brightness",
          "vcp": "10",
          "value": 25,
          "maximum": 100,
          "importPolicy": "Default"
        },
        {
          "name": "input-select",
          "vcp": "60",
          "value": 15,
          "maximum": 18,
          "importPolicy": "ExplicitInputOptIn"
        }
      ]
    }
  ]
}
```

Rules:

- `exportedAtUtc` is ISO 8601 UTC.
- Alias and model are diagnostic snapshots. EDID serial is the only matching identity.
- VCP is the canonical uppercase two-digit hexadecimal code and must agree with `name`.
- Value and maximum are unsigned integers. Import validates the target value against the live
  maximum; the exported maximum is diagnostic only.
- Monitor serials and setting names are unique case-insensitively.
- `Default` and `ExplicitInputOptIn` are the only version-1 import policies.
- Version-1 snapshots contain only safe-catalog settings.
- Export writes through a temporary file and atomic replace so interruption cannot leave a
  partially valid snapshot.

## 10. Command-specific JSON contracts

All records are registered on `CliJsonContext` and use the existing camel-case source-generation
policy. Outcome strings use the exact enum names from section 8.

### 10.1 Shared rows

```csharp
public sealed record JsonVcpOperationRow(
    string Alias,
    string EdidSerial,
    string? Setting,
    string Vcp,
    uint? Before,
    uint? Target,
    uint? Maximum,
    string Outcome,
    string? Detail);

public sealed record JsonSettingReading(
    string Name,
    string Vcp,
    bool Readable,
    uint? Value,
    uint? Maximum,
    bool WriteEnabled,
    string? Detail);

public sealed record JsonCapturedSettingRow(
    string Alias,
    string EdidSerial,
    string Setting,
    string Vcp,
    bool Readable,
    uint? Value,
    uint? Maximum,
    string? Detail);
```

### 10.2 Inspection

```csharp
public sealed record JsonSettingsMonitor(
    string Alias,
    string EdidSerial,
    string Model,
    IReadOnlyList<JsonSettingReading> Settings);

public sealed record JsonSettingsInspectResponse(
    IReadOnlyList<JsonSettingsMonitor> Monitors);
```

### 10.3 Adjustment and cycle

```csharp
public sealed record JsonSettingsAdjustResponse(
    bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);

public sealed record JsonSettingsCycleResponse(
    bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);
```

### 10.4 Settings profiles

```csharp
public sealed record JsonSettingsProfileRow(
    string Name,
    int MonitorCount,
    int SettingCount);

public sealed record JsonSettingsProfilesResponse(
    IReadOnlyList<JsonSettingsProfileRow> Profiles);

public sealed record JsonSettingsCaptureResponse(
    string Profile,
    bool Saved,
    int MonitorsUpdated,
    int SettingsCaptured,
    IReadOnlyList<JsonCapturedSettingRow> Results);

public sealed record JsonSettingsApplyResponse(
    string Profile,
    bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);

public sealed record JsonSettingsDeleteResponse(
    string Profile,
    bool Deleted);
```

Capture returns one row for every requested monitor/setting pair. If any row has
`Readable = false`, `Saved` is false, both counts are zero, exit code is `1`, and configuration is
byte-identical.

### 10.5 Export, diff, and import

```csharp
public sealed record JsonSettingsExportResponse(
    string Path,
    int SchemaVersion,
    int MonitorCount,
    int SettingCount,
    IReadOnlyList<JsonSettingsMonitor> Monitors);

public sealed record JsonSettingsDiffRow(
    string Alias,
    string EdidSerial,
    string Setting,
    string Vcp,
    uint? Current,
    uint Target,
    uint? Maximum,
    bool Changed,
    string Outcome,
    string? Detail);

public sealed record JsonSettingsDiffResponse(
    bool AnyChanged,
    bool AnyFailed,
    IReadOnlyList<JsonSettingsDiffRow> Results);

public sealed record JsonSettingsImportResponse(
    string Path,
    bool IncludedInput,
    bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);
```

Export returns readable and unreadable inspection rows. Only readable settings contribute to
`SettingCount` or the snapshot file.

### 10.6 Power and identification

```csharp
public sealed record JsonPowerResponse(
    string Action,
    bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);

public sealed record JsonIdentificationRow(
    string Alias,
    string EdidSerial,
    string Model,
    string Method,
    int DurationSeconds,
    string Outcome,
    string? Detail);

public sealed record JsonIdentifyResponse(
    bool AnyFailed,
    IReadOnlyList<JsonIdentificationRow> Results);
```

Identification method is exactly `Overlay`, `BrightnessFallback`, or `Unavailable`. Outcome is
exactly `Displayed`, `Restored`, or `Failed`.

Each invocation writes exactly one JSON document to standard output. Diagnostics remain on
standard error. Errors use the existing `JsonErrorResponse`.

## 11. Exit codes and failure logging

Existing process exit codes remain:

| Code | Meaning in Phase 2 |
|---:|---|
| `0` | Command completed as designed. Diff differences, excluded input-select entries, and acknowledged-but-unverifiable power-off writes are successful results. |
| `1` | At least one requested target was absent, unreadable, unsupported, out of range, collided, or failed. |
| `2` | Usage, catalog, profile, configuration, snapshot, version, duplicate, or serial-mismatch error discovered before writes. |
| `3` | No target hardware was detected. |

An `AcknowledgedUnverifiable` result does not set `AnyFailed`. An `Excluded` result does not set
`AnyFailed`. `Absent`, `Unreadable`, `Unsupported`, `OutOfRange`, `Collision`, and `Failed` do.

The failure log generalizes to accept a `VcpOperationReport`. Managed mutation failures are
recorded. Read-only inspection, diff, profile listing, and export-read failures do not create
failure-log entries.

## 12. Locking, ordering, and interruption

Locks are never nested.

### Hardware-only commands

Adjustment, cycle, profile application, diff, import, power, and hardware-backed inspection:

1. validate syntax, catalog names, profile/snapshot structure, and static safety rules;
2. acquire `HardwareLock`;
3. enumerate and resolve monitors freshly;
4. perform required reads and preflight;
5. execute writes, verification, and retries where applicable;
6. produce an immutable report; and
7. release the lock before formatting output or writing ordinary files.

Snapshot export reads hardware under `HardwareLock`, releases it, then atomically writes the
snapshot file.

### Profile capture

1. validate syntax and catalog permissions;
2. acquire `HardwareLock`;
3. enumerate, resolve, and batch-read every requested value;
4. if any read failed, release the lock and return without touching configuration;
5. release `HardwareLock`;
6. acquire `ConfigFileLock`;
7. reload the latest configuration so concurrent `desiredSource` changes are preserved;
8. revalidate that every captured serial still belongs to a configured monitor;
9. merge only the selected profile entries and save atomically; and
10. release `ConfigFileLock`.

### Identification

Overlay-only identification needs no hardware lock. Brightness fallback acquires the hardware
lock immediately before reading brightness and holds it through restoration verification. Disposal
and interruption always attempt restoration in `finally`.

## 13. Hardware characterization gate

Every catalog code newly enabled for managed writing must complete this procedure on every
available test-rig monitor that reports the code readable:

1. Read and record original value and maximum.
2. Choose a safe alternate value known to be valid for that monitor and different from the
   original. Discrete codes require an explicitly known alternate; the maximum is not treated as
   an enumeration.
3. Write the alternate and measure elapsed time to the first correct read-back.
4. Restore the exact original value and verify restoration.
5. Repeat the alternate-write and restoration cycle three times.
6. If any restoration fails, stop characterization for that code and document the required manual
   recovery. The catalog write operation remains disabled.
7. Compute the settle polling budget as 2.2 times the worst observed first-correct-read time,
   rounded up to the next 100 ms, with a 300 ms minimum.
8. Record monitor models, serial-redacted identifiers, original/alternate values, all timings,
   restoration results, and the resulting settle policy in the implementation verification
   record.

Brightness retains the existing 300 ms evidence. Input select retains the existing 2000 ms
evidence. Power-off is acknowledgement-only and does not claim read-back characterization.
Power-on/toggle managed verification remains disabled until D6 on-state characterization succeeds.

Automated tests never count as real-hardware characterization. A skipped or unavailable hardware
run is reported as not verified, never as passed.

## 14. Testing and performance gates

### Unit and contract tests

- Catalog names, codes, permissions, import policy, and settle-policy gating.
- Adjustment checked arithmetic, clamping, unreadable values, and per-monitor maximums.
- Cycle ordering, wraparound, current-not-in-list behavior, duplicates, and out-of-range values.
- Generic execution, fresh re-enumeration, collisions, retry, recovery, verified reversion,
  acknowledgement-only behavior, and partial results.
- Behavior-preserving `SwitchExecutor` facade tests.
- Batched reads preserve order, include failed readings, never parallelize, and close handles.
- Schema-v3 loading, one-time backup, schema-v4 validation, atomic save, and preservation of the
  Phase 1 source-map projection.
- Atomic capture and concurrent `desiredSource` preservation.
- Exact CLI grammar, mutually exclusive flags, explicit target requirement, and duration bounds.
- Exact source-generated JSON documents for every new command and every outcome.
- Snapshot version, golden-file round trip, diff, input exclusion, opt-in input apply, unknown
  code, duplicate, serial mismatch, unsupported write, and malformed-file behavior.
- Identification ordering, overlay disposal, duration, brightness fallback, interruption, and
  restoration.

### Input-path regression gate

Tests prove that bare cycle, `switch`, `profile`, `toggle`, `status`, and `reconcile` retain:

- the same planned VCP writes;
- the same number and order of hardware operations;
- the same result classifications;
- the same JSON and exit codes;
- the same `desiredSource` behavior; and
- no settings-profile enumeration or additional file/hardware read.

On the same hardware rig, compare ten warm published-binary runs immediately before and after the
executor extraction. Median `switch --no-verify` and bare-cycle latency must not regress by more
than 10 percent. No new runtime dependency may enter the input path.

### Completion gate

Before each implementation slice is declared complete:

- run its focused CLI/core tests;
- run the full solution test suite;
- publish NativeAOT from PowerShell or a Visual Studio Developer Prompt;
- run the applicable real-hardware characterization separately;
- verify active documentation and command help;
- run `git diff --check`; and
- state explicitly which hardware tests ran and which did not.

## 15. Delivery decomposition

The approved design is one product phase, but implementation uses independently reviewable plans:

1. **Foundation:** generic executor, behavior-preserving switch facade, catalog, batched reads,
   outcomes, and characterization harness.
2. **Direct settings:** curated inspection, adjustment, and explicit value cycling.
3. **Settings profiles:** schema version 4, migration backup, validation, listing, atomic capture,
   application, and deletion.
4. **Snapshots:** versioned export, diff, guarded apply-only import, and input-select opt-in.
5. **Power:** on, recoverable off, toggle, acknowledged-unverifiable reporting, and hard-off
   documentation.
6. **Identification:** bounded standalone overlay and brightness fallback.
7. **Integration and release:** JSON contract consolidation, documentation, regression,
   performance, NativeAOT publication, and hardware-verification evidence.

Each slice must leave working, testable software and may be reviewed or rejected independently.

## 16. Explicit non-goals

Phase 2 does not include:

- combined input/settings scenes;
- implicit settings application during input switching;
- automatic settings reconciliation after resume, unlock, or topology change;
- hard-off as a managed command;
- arbitrary or user-extensible managed VCP catalogs;
- cross-monitor snapshot retargeting;
- a general non-interactive monitor configuration editor;
- a PowerShell module or hardware-owning PowerShell component;
- a daemon, Windows service, tray UI, global hotkeys, IPC bridge, MCP server, or HTTP API; or
- changes to the schema-v3 input-profile source map beyond its lossless inclusion in schema 4.

## 17. Acceptance criteria

Phase 2 is complete when:

- every command in section 6 implements its exact targeting and flag contract;
- all new JSON responses match section 10 and serialize through `CliJsonContext`;
- settings profiles persist per-monitor safe settings without changing or duplicating input
  profiles;
- input commands remain behaviorally and measurably unchanged within the section 14 gate;
- managed writes are impossible for uncharacterized catalog entries;
- snapshots validate before writes, match only by EDID serial, exclude input select by default,
  and never mutate configuration;
- power-off is truthfully reported as acknowledged but unverifiable and managed hard-off does not
  exist;
- identification is bounded and restores brightness on every fallback exit path;
- schema-v3 migration creates its one-time backup and preserves the complete Phase 1 source-map
  projection;
- focused and full automated tests pass;
- NativeAOT publish succeeds;
- real-hardware evidence is reported separately and truthfully; and
- active documentation presents `cmm.exe` as the only supported owner of settings and monitor
  operations.
