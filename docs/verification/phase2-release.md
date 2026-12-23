# Phase 2 release verification record

> **Historical record.** This describes one development checkpoint on 2026-08-01. Commit hashes and
> branch names refer to development history that is not published. For current hardware support, see
> [Hardware support](../hardware-support.md). The tool was then named `cmm`.

## Evidence scope

Recorded on **2026-08-01** in the `codex/native-settings-phase2` worktree at
commit `62fb4da37da46b95e46242c4429bd3b7d73a710c`.

This is an automated-build record, not a real-hardware verification record.
The checks below use test doubles only where the test suite provides them. A skipped,
unavailable, or safety-prohibited check is recorded as **not run**; it is not a pass.

## Current release decision

**Hardware testing is deferred (2026-08-01).** No real-panel command, test, or published-binary
smoke is scheduled or authorized by this record. All hardware rows below remain **not run** or
**not verified**; the deferral does not convert them to a pass, failure, or implementation defect.
If testing resumes, obtain a new, exact approval for the monitor/serial, command, value where
applicable, recovery procedure, and operator-present window. Use
[phase2-vcp-characterization.md](phase2-vcp-characterization.md) as the non-execution record,
not as an approval template.

## Current tracking update

The implementation and documentation tasks are complete. Core and CLI automated suites, an
isolated NativeAOT publish, the safe published `--help` smoke, and the source/documentation review
are recorded below. The remaining external validation gates are deliberately deferred:

- Real-hardware command and hardware-project verification.
- Same-rig input-path performance comparison using matching pre- and post-foundation binaries.
- The unfiltered solution gate, which is unsafe while the hardware gate is deferred; its prior
  mutation-excluding attempt timed out and is not counted as pass or fail.

This update records status only and does not authorize or schedule a live test.

| Environment | Value |
|---|---|
| Host OS | Windows 10.0.26200, x64 |
| .NET SDK | 10.0.110 (`f7d90799ce`) |
| MSBuild | 18.0.11+f7d90799ce |
| Target RID | `win-x64` |

## Automated gates run

| Gate | Exact command | Result |
|---|---|---|
| Core tests | `dotnet test tests\Cmm.Core.Tests` | **PASS** — exit 0; 531 passed, 0 failed, 0 skipped. The build emitted one existing xUnit analyzer warning, `xUnit2031`, in `FakeHardwareTests.cs:16`; it did not fail the test run. |
| CLI tests | `dotnet test tests\Cmm.Cli.Tests` | **PASS** — exit 0; 580 passed, 0 failed, 0 skipped. |
| NativeAOT publish | `dotnet publish src\Cmm.Cli -c Release -o C:\tmp\cmm-phase2-release-20260801 --no-restore` | **PASS** — exit 0 after native-code generation. Artifact: `C:\tmp\cmm-phase2-release-20260801\cmm.exe` (7,870,976 bytes). The initial sandboxed invocation returned exit 1 only because the sandbox denied creating that output directory; the identical isolated publish rerun with the required filesystem approval succeeded. |
| Whitespace check | `git diff --check` | **PASS** — exit 0; no diagnostics for the Task 5 source diff. The final record check below covers the current Task 6 script and documentation diff. |

The publish target is intentionally outside the repository. It does not update the tracked
`release\cmm.exe`; that file was already modified before this verification task and remains
outside this task's scope.

## Gates deliberately not run

| Gate | Status | Reason |
|---|---|---|
| Hardware test project | **deferred; not run** | `dotnet test tests\Cmm.Hardware.Tests` can exercise real monitor paths. Hardware testing is deferred; no fresh, exact approval covers a monitor, setting/value, recovery procedure, or power operation. |
| Unfiltered solution test | **not run** | `dotnet test cmm.sln` includes the hardware project and can invoke the pre-existing brightness mutation/restoration tests identified in [phase2-vcp-characterization.md](phase2-vcp-characterization.md). It is not safe without the same explicit approval. |
| Published help smoke | **PASS** | `C:\tmp\cmm-phase2-release-20260801\cmm.exe --help` — exit 0. It printed the Phase 2 command families and safety warning without accessing configuration or hardware. |
| Published settings-profile smoke | **not run** | `C:\tmp\cmm-phase2-release-20260801\cmm.exe settings profiles --json` was not invoked. The task deliberately does not use the live machine's configuration as release evidence. |
| Published settings-inspect smoke | **not run** | `C:\tmp\cmm-phase2-release-20260801\cmm.exe settings inspect Main --json` can enumerate and read a live monitor. It was not run without an approved rig and exact monitor target. |
| Real-hardware command verification | **deferred; not verified** | Hardware testing is deferred. No direct setting write, profile apply, snapshot import, power command, live inspect/export/diff, or identify operation was approved or run. See [phase2-vcp-characterization.md](phase2-vcp-characterization.md) for the separate characterization status. |

## Phase 2 hardware verification status

**Not verified.** This Task 7 documentation update ran no hardware command, test, or smoke. No
fresh exact approval or approved rig was available. The detailed command and catalog-code matrix
is maintained in [phase2-vcp-characterization.md](phase2-vcp-characterization.md); this release
record summarizes the outcome without converting a non-run into a pass.

| Verification class | Status |
|---|---|
| Read-only live operations: direct inspect, snapshot export, snapshot diff | **not run; not verified** — no approved rig or exact monitor/serial target. |
| Panel writes: direct adjust/cycle, settings-profile apply, snapshot import | **not run; not verified** — no fresh exact approval, target values, or recovery procedure. |
| Managed power: `on`, `off`, `toggle` / VCP `0xD6` | **not run; not verified** — each action needs separate hazardous-command approval; raw `D6 5` was not run. |
| Identify | **not run; not verified** — no approved rig/restoration observation for the possible brightness fallback. |
| Catalog codes `0x10`, `0x12`, `0x14`, `0x16`, `0x18`, `0x1A`, `0x60`, `0x62`, `0x8D`, `0xD6` | **not run; not verified for Phase 2** — see the per-code matrix. Historical Phase 1 brightness evidence is not a new Phase 2 characterization. |

## Health and risk tooling

Health and risk checks were requested for touched production files. No code-health
MCP tool or command-line integration was exposed in this session, so `get_health` and `get_risk`
were **unavailable and not run**. No substitute score is claimed. This task created only this
verification document and made no production-file change. The current Task 7 update is also
documentation-only and made no production-file change.

## Diagnostic limits

- Core and CLI green tests are automated evidence only; they do not establish monitor firmware,
  DDC/CI, power-state, snapshot-restore, or overlay behavior on a physical rig.
- The NativeAOT result proves a publish artifact was produced at the stated path. Its `--help`
  command was executed successfully and verifies that safe help path only; it does not prove
  configuration-dependent or hardware-dependent published-binary behavior.
- Performance comparison and real-hardware evidence are separate remaining gates. They must be
  recorded as their own measurements/approved runs rather than inferred from this record.

## Final record check

At the Task 5 checkpoint, `git diff --check` was rerun after this file was added and returned
**PASS** — exit 0 with no diagnostics. The Task 6 check covered the measurement-tool and
release-record diff. The Task 7 documentation-only check, `git diff --check`, returned **PASS** —
exit 0 with no diagnostics for its two-document update.

## Input-path performance gate

**Status: not verified.** No matching pre-foundation published binary and no approved, stable
hardware rig/configuration pair were available for this task. No `cmm.exe` timing command was run,
and no estimate is substituted for a same-rig measurement.

`tools\Measure-InputPath.ps1` accepts explicit before/after executable paths, an argument array,
a scenario, a rig identifier, output CSV path, and an iteration count of at least ten. It warms each
binary once outside the sample set, then records ten or more `Stopwatch` samples per binary. Each
CSV row retains a generated `RunId`, the role, resolved executable path, SHA-256 hash, JSON-encoded
arguments, warmup or sample marker, elapsed milliseconds, exit code, stdout, stderr, rig
identifier, scenario, and UTC timestamp. The supplied CSV may append several runs, so each
invocation also writes an immutable `CSV-path.RunId.summary.json` record containing the same RunId,
both medians, percentage change, hashes, and gate result. A summary reports the 10-percent gate
false when any sampled command exits nonzero.

The script was self-tested with the local `cmd.exe` fake process, not `cmm.exe` or monitor
hardware. The fake emits `stdout`, emits `stderr`, and returns exit code 7. With ten iterations it
produced 22 CSV rows (two warmups and twenty samples), retained both streams and every nonzero exit
code, wrote the matching RunId summary, and reported `AllSamplesSucceeded = false` and
`WithinTenPercentGate = false`. The temporary CSV and summary were removed after assertions. This
proves script mechanics only; it is not a performance or real-hardware result.

When matching binaries and an approved rig are available, run the tool separately for
`switch <source> --no-verify` and bare cycle with the same `RigIdentifier` and configuration. Record
the emitted CSV paths, RunIds, matching summary paths, hashes, arguments, all samples, and medians
here. Only then can a final median regression of no more than 10 percent be evaluated.

## Final acceptance audit (Task 8 preparation)

**Audit scope:** committed range `8aa80d3..f949f40` on `codex/native-settings-phase2`, inspected
on 2026-08-01. This is a source-and-automated-evidence ledger, not a declaration of final Phase 2
acceptance. “Implemented” means the named current source and test evidence exist; it does not turn
a fake-hardware test into a physical-monitor result.

### Section 6 command surface

| Design command(s) | Current implementation and checkpoint | Automated evidence | Audit status |
|---|---|---|---|
| `settings inspect`, `settings adjust`, `settings cycle` | `SettingsCommand`, `SettingsInspector`, `SettingsAdjustmentPlanner`, `VcpExecutor`, and `ConfiguredMonitorSelector`; direct-settings checkpoints `e322234` and `0ca26fd`. | `SettingsCommandTests`, `SettingsAdjustmentPlannerTests`, `SettingsInspectorTests`, `VcpExecutorTests`, and `ArgParsingTests` cover explicit alias/`--all`, catalog names, deltas, cycle order, verification flags, preflight, and partial outcomes. | **Implemented; automated evidence recorded.** No live setting read/write was run. |
| `settings profiles`, `capture`, `apply`, `delete` | `SettingsCommand`, `SettingsProfileService`, `SettingsConfigValidator`, and schema-v4 `ConfigStore`; checkpoints `1dfebc1`, `0efd3c6`, `3f767dd`, and `1628618`. | `SettingsProfileCommandTests`, `SettingsProfileServiceTests`, `SettingsConfigValidatorTests`, `ConfigMigrationTests`, and `ConfigStoreTests` cover separated namespaces, atomic capture, serial scope, latest-config reload, locks, and delete/apply errors. | **Implemented; automated evidence recorded.** No live capture/apply was run. |
| `settings export`, `diff`, `import` | `SettingsCommand`, `SettingsSnapshotService`, `SettingsSnapshotValidator`, and `SettingsSnapshotJsonContext`; checkpoints `e3a040e`, `41d31b5`, `a3fb353`, and `fb902d8`. | `SettingsSnapshotCommandTests`, `SettingsSnapshotServiceTests`, `SettingsSnapshotValidatorTests`, and `SettingsSnapshotSerializationTests` cover version 1, full validation before reads/writes, serial-only matching, input exclusion/opt-in, atomic output, and no configuration mutation. | **Implemented; automated evidence recorded.** No live export/diff/import was run. |
| `power on`, `off`, `toggle` | `PowerCommand` and `PowerPlanner`; checkpoints `4fe82c0`, `bbdbdde`, and `3c2ed20`. | `PowerCommandTests` and `PowerPlannerTests` cover explicit targets, values 1/4 only, acknowledgement-only off, disabled on/toggle verification, and rejected hard-off action. | **Implemented; automated evidence recorded.** Every real power action remains **not verified**. |
| `identify` | `IdentifyCommand`, `IdentificationService`, `HardwareLockedIdentifier`, and `Win32Identifier`; checkpoints `a0a2b42`, `77e851d`, `97a8dc9`, and `f07ad0a`. | `IdentifyCommandTests`, `IdentificationServiceTests`, `HardwareLockedIdentifierTests`, `IdentifierTests`, and `Win32IdentifierTests` cover duration bounds, serial-before-setup resolution, ordering, disposal, cancellation, overlay/no-lock, brightness fallback, and restoration. | **Implemented; automated evidence recorded.** No overlay/fallback run on a physical rig was observed. |

### Section 10 JSON contracts

| Design response root(s) | Current implementation | Automated evidence | Audit status |
|---|---|---|---|
| Shared rows, inspect, adjust, and cycle | `CliJsonContext` declares `JsonVcpOperationRow`, `JsonSettingReading`, `JsonSettingsMonitor`, `JsonSettingsInspectResponse`, `JsonSettingsAdjustResponse`, and `JsonSettingsCycleResponse`; `JsonReporter` writes their generated type information. | `JsonOutputTests` exact inspect/adjust/cycle documents, nullable rows, uppercase VCP values, every generic outcome, and one-document output. | **Implemented and source-generated.** |
| Settings-profile list/capture/apply/delete | `CliJsonContext` declares command-specific profile roots; `JsonReporter` has separate writer paths. | `JsonOutputTests` exact documents for listing, successful/failed capture, partial apply, and delete. | **Implemented and source-generated.** |
| Snapshot export/diff/import | `CliJsonContext` declares export, diff, and import roots; `JsonReporter` dispatches each separately. | `JsonOutputTests` exact readable/unreadable export, diff, default exclusion, and explicit input import documents; `SettingsSnapshotCommandTests` verifies command JSON output. | **Implemented and source-generated.** |
| Power and identification | `JsonPowerResponse`, `JsonIdentificationRow`, and `JsonIdentifyResponse` are individually registered and written. | `JsonOutputTests` exact on/off/toggle, acknowledgement-only off, mixed failure, all identification methods/outcomes, plus the compile-time all-root registry. | **Implemented and source-generated.** |
| JSON envelope behavior | `JsonReporter` writes one document and `JsonErrorResponse`; commands provide diagnostics separately. | `JsonOutputTests` covers one stdout document, camel case, retained nulls, stderr diagnostics, and parseable `JsonErrorResponse` failures. | **Implemented and automated-evidenced.** |

### Cross-cutting acceptance criteria

| Criterion | Current source/tests/commits | Audit status |
|---|---|---|
| Schema-v3 migration, one-time backup, and input-path isolation | `ConfigMigration`, `ConfigStore`, `InputConfigDocument`, and `CommandContext`; checkpoints `3f767dd`, `4b10989`, `d4e2921`, and `1628618`. `ConfigMigrationTests`, `ConfigStoreTests`, `InputConfigIsolationTests`, and `PhaseOneRegressionTests` cover backup, opaque profiles, one input read, preserved desired source, frozen traces, JSON, and exit codes for bare cycle, switch, profile, toggle, status, and reconcile. | **Implemented and automated-evidenced.** |
| Fail-closed catalog and mutation outcomes | `VcpSettingCatalog`, `VcpExecutor`, `VcpOperationTypes`, and `FailureLog`; checkpoints `697b7be`, `8619eb0`, and `0f446ec`. `VcpSettingCatalogTests`, `VcpExecutorTests`, `VcpOperationTypesTests`, and `FailureLogTests` cover permission gating, outcomes, retries, collisions, and logging. | **Implemented and automated-evidenced.** Brightness evidence is historical; newly enabled-code characterization is **not verified**. |
| Snapshot serial binding and apply-only input safety | `SettingsSnapshotValidator` and `SettingsSnapshotService`; snapshot checkpoints listed above. Validation/service/command tests cover duplicate/unknown/mismatched data, exact serial matching, default input exclusion, explicit opt-in, and no `config.json` change. | **Implemented and automated-evidenced.** Physical restore/import behavior is **not verified**. |
| Recoverable power only | `PowerPlanner` restricts managed values; `Program`/README document raw `D6 5` as hazardous, not managed. `PowerPlannerTests`, `PowerCommandTests`, and `DocumentationContractTests` cover the restriction. | **Implemented and automated-evidenced.** Real D6 recovery behavior is **not verified**. |
| Bounded identification restoration | `IdentificationService`, `HardwareLockedIdentifier`, and `BrightnessFlashIdentifier`; identification test suites listed above. | **Implemented and automated-evidenced.** Physical overlay/fallback behavior is **not verified**. |
| Active documentation and explicit non-goals | `README.md`, `docs/native-cmm-usage.md`, `Program.WriteUsage`, and `DocumentationContractTests`; documentation checkpoint `62fb4da`. | **Implemented and automated-evidenced.** The static non-goal scan found only documentation/test prohibitions, the raw-hazard help text, standard interop identifiers, and the in-scope `SettingsProfileService`; no excluded production feature was identified. |

### Gate, scope, and cleanliness facts

- `git diff --check 8aa80d3..HEAD` passed during this audit. The committed range contains 105 files,
  16,995 insertions, and 318 deletions; it is an intentionally broad Phase 2 range, not a small
  cleanup-only change.
- Before this acceptance-ledger edit, `git status --short --branch` reported the branch ahead of
  `origin/codex/native-settings-phase2` by 52 commits and only `release/cmm.exe` modified. That
  generated binary was pre-existing, intentionally excluded from the Phase 2 source commits, and
  is still not a Task 8 change. This ledger itself is an uncommitted documentation update pending
  the final evidence checkpoint.
- Recorded automated evidence includes the Task 5 Core suite (531 passed), CLI suite (580 passed),
  NativeAOT publish, and safe published `--help` smoke. Task 8 then reran the same Core suite
  (531 passed), CLI suite (580 passed), and an isolated NativeAOT publish to
  `C:\tmp\cmm-phase2-final-audit` (all exit 0) after this ledger was drafted.
- `dotnet test tests\Cmm.Hardware.Tests` and unfiltered `dotnet test cmm.sln` remain **not run**:
  they may exercise real monitor paths without fresh exact approval. No live inspect/export/diff,
  direct setting write, profile apply, snapshot import, power action, or identify command was run.
- The documented mutation-excluding solution filter was attempted during Task 8, but the runner
  timed out after 124 seconds before a test result was produced. It is **not counted as pass or
  fail**, does not replace the unfiltered solution gate, and its child `dotnet` processes were
  confirmed stopped. The completed Core and CLI project suites remain the applicable automated
  results.
- The input-path timing tool has a no-hardware fake-process self-test only. The required matching
  pre-foundation binary, ten warm same-rig measurements for both commands, and at-most-10-percent
  median comparison remain **not verified**.

### Acceptance conclusion

The command, JSON, isolation, catalog, snapshot, power, identification, documentation, and
non-goal source requirements have current implementation and automated-evidence mappings above.
Final Phase 2 acceptance remains **open** until the required full automated gate can run safely,
the matching-binary performance measurement is available, and separately approved real-hardware
evidence is recorded. This conclusion deliberately does not downgrade those missing gates to
passed or infer them from unit tests.
