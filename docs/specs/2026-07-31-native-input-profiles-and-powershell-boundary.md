# Product Spec: Native Input Profiles and PowerShell Boundary

**Date:** 2026-07-31
**Status:** Draft for user review; no implementation started.
**Scope:** Make `cmm.exe` the only supported owner of monitor configuration and monitor operations. Retain the prior PowerShell implementation unchanged under `legacy/`, but remove it from the supported product surface.

## 1. Product goal

Input switching remains the primary job. A user must be able to press a Stream Deck button with no arguments and cycle their configured input profiles quickly and safely. They must also be able to target one named input profile, optionally requesting native verification.

The native executable, not PowerShell, owns every decision that affects monitor hardware or persisted monitor state. PowerShell is limited to optional launch artifacts for callers that cannot pass executable arguments, such as individual Stream Deck buttons.

## 2. Decisions

| Decision | Choice | Rationale |
|---|---|---|
| Primary interface | `cmm.exe` | One native code path owns configuration, planning, DDC/CI, locking, verification, retries, reporting, and exit codes. |
| Bare invocation | Preserve `cmm` source cycling | A no-argument executable is directly compatible with the Stream Deck's Open action. |
| Input-profile model | Treat each existing named source mapping as an **input profile** in the user-facing CLI | The schema-v3 source map already expresses one target input per monitor. Duplicating it in a second profile store would create two sources of truth. |
| Named profile invocation | Add a native `cmm profile <name>` command | Provides an explicit, discoverable profile-oriented surface while retaining `cmm switch <source>` as a compatible command. |
| Verification | Support explicit `--verify` for a named profile; retain existing `--no-verify` behavior for compatible commands | Callers can request native bounded verification without a wrapper implementing its own polling or retry policy. |
| Stream Deck named buttons | Use a thin launcher artifact only when arguments are required | A launcher serializes a native command; it never imports a module, changes configuration, or accesses DDC/CI. |
| Legacy module | Preserve under `legacy/`, remove from active documentation | It remains historical/recovery material only; it is not a supported interface or a second configuration authority. |

## 3. Current implementation status

### Native application

| Capability | Status | Current behavior |
|---|---|---|
| Stable monitor identity and DDC/CI access | Implemented | Resolves monitors by EDID serial at call time; owns the global hardware lock and bounded hardware behavior. |
| Native persisted configuration | Implemented | Schema-v3 configuration lives at `%APPDATA%\Cmm\config.json`; it contains monitors, input mappings, canonical source labels, and `desiredSource`. |
| Cycle input switching | Implemented | Bare `cmm` cycles to the next configured source with no arguments. |
| Named source switching | Implemented | `cmm switch <source>` applies the matching input mapping to configured monitors. |
| Toggle, status, and reconcile | Implemented | `toggle`, `status`, and `reconcile [source]` share the native planner, executor, reporting, and failure log. |
| Setup, discovery, and diagnosis | Implemented | `setup`, `list`, `doctor`, and brightness-only `selftest` are available. |
| Raw VCP escape hatch | Implemented | `get <monitor> <vcp>` and `set <monitor> <vcp> <value>` exist; supported commands provide JSON output where automation needs it. |
| Resume/unlock automation | Implemented | `scripts/Register-CmmResumeTask.ps1` registers a current-user scheduled task that invokes native `cmm reconcile`; no resident wrapper is required. |
| First-class input-profile command | Not implemented | Source labels act like input profiles internally, but there is no `cmm profile` command or profile listing surface. |
| Positive verification switch | Not implemented | The current CLI has `--no-verify`; it does not accept explicit `--verify`. |
| Native configuration CRUD | Not implemented | Setup is interactive. There is no non-interactive native surface to list or edit source/profile mappings. |

### PowerShell and documentation

| Capability | Status | Current behavior |
|---|---|---|
| Historical PowerShell module | Retained under `legacy/` | Exports monitor, alias, profile, VCP, power, settings-export, and Stream Deck helper cmdlets against the old schema-v2 store. |
| Supported modern PowerShell surface | Not implemented | There is no thin PowerShell module or dedicated launcher folder that delegates solely to `cmm.exe`. |
| Direct no-argument Stream Deck action | Implemented | Pointing Stream Deck at bare `cmm.exe` uses the native cycle action. |
| Named-profile Stream Deck action | Not implemented | Stream Deck cannot reliably supply executable arguments; a generated no-argument launcher is required for named profiles. |
| Legacy-reference cleanup | Not implemented | The root README and project guidance still present the module, `CMM.ps1`, wrapper paths, and legacy shortcuts as active usage. |

## 4. Phase 1 — native input profiles

### Outcome

Users can cycle their configured input profiles with bare `cmm.exe`, apply one named input profile with a native command, request verification when needed, and create argument-free Stream Deck launchers for named profiles. The existing source-map data remains the only input-switching configuration.

### Functional requirements

1. **Profile terminology without duplicate state.** A named schema-v3 source is presented as an *input profile* in the new profile commands and documentation. Its per-monitor input mappings remain the canonical definition.
2. **Cycle compatibility.** Bare `cmm` continues to determine the next configured profile/source and apply it. Existing cycle behavior, hardware locking, output, exit codes, and `desiredSource`-backed reconciliation remain intact.
3. **Named profile command.** `cmm profile <name>` applies the existing mapping named `<name>`. It reports the same per-monitor outcomes as `switch` and updates the persisted desired target used by `reconcile`.
4. **Verification option.** `cmm profile <name> --verify` explicitly requests the native verification and retry path. `--verify` and `--no-verify` are mutually exclusive. Existing `switch`, `toggle`, and bare-cycle verification defaults are preserved unless separately changed by an approved compatibility decision.
5. **Profile discovery.** `cmm profiles` lists configured input-profile names and their cycle order. It supports `--json` with a stable, source-generated response schema.
6. **Command compatibility.** `cmm switch <source>` remains supported and targets the same mapping as `cmm profile <name>`. No legacy PowerShell profile is read or written after the current one-time native migration path.
7. **Named Stream Deck launchers.** Add a dedicated PowerShell launcher utility outside `legacy/` that produces one argument-free `.cmd` or `.bat` file per named profile. Each generated file invokes the resolved `cmm.exe` path plus the selected native profile command and preserves the native exit code. It contains no configuration, monitor discovery, DDC/CI, retry, or verification logic.
8. **Documentation cleanup.** Rewrite active README and agent-facing guidance around `cmm.exe`; remove instructions to import the legacy module, invoke `CMM.ps1`, use wrapper paths, or generate legacy shortcuts. Keep the `legacy/` directory but do not advertise it as a supported entry point.

### Phase 1 acceptance criteria

- Bare `cmm.exe` still cycles input profiles without arguments.
- `cmm profile Work` and `cmm switch Work` target the same native mapping and return equivalent monitor outcomes.
- `cmm profile Work --verify` runs only native verification and retry behavior.
- `cmm profiles --json` emits machine-readable profile names and cycle order without human text on standard output.
- A generated named-profile launcher can be opened by Stream Deck without arguments and invokes only `cmm.exe`.
- No Phase 1 runtime path imports or invokes `legacy/ControlMyMonitor`, `legacy/CMM.ps1`, or reads the schema-v2 store except the existing one-time migration code.
- README and project guidance name `cmm.exe` as the supported interface and no longer present legacy PowerShell usage as an installation or operational path.

### Phase 1 non-goals

- Generic brightness, contrast, power, or arbitrary-VCP profiles.
- PowerShell cmdlets that duplicate native commands.
- A resident daemon, service, IPC bridge, MCP server, or HTTP API.
- Replacing the existing interactive setup wizard with a full non-interactive configuration editor.

## 5. Phase 2 — monitor settings and native switches

### Outcome

The native application gains the non-input monitor functionality that was available only in the historical module, while retaining input profiles as the primary, fast path.

### Planned native capabilities

| Capability | Native direction |
|---|---|
| Settings profiles | Extend the profile model to include explicitly selected VCP settings such as brightness and contrast, with a clear distinction from input profiles. |
| Relative VCP changes | Add native step/increment and value-cycle commands that perform the read, bounds handling, and write under the existing hardware lock. |
| Power controls | Add native on, off, and toggle commands over VCP `D6`, including safe defaults and clear warnings for hard-off modes. |
| Settings inspection | Add a curated native VCP sweep with structured output; do not blindly scan all 256 codes. |
| Export and restore | Add native settings export, dry-run/diff, and guarded import. Input-select restoration remains opt-in because it can change topology. |
| Identification | Add standalone native monitor identification for one monitor or all monitors, separate from setup. |
| Automation surface | Expand stable JSON responses first. A later thin PowerShell module may convert those responses into objects and add completion, but it must remain a client of `cmm.exe`. |

### Phase 2 constraints

- Input switching must not become slower or require a settings-profile read.
- No PowerShell component may become an alternate owner of monitor configuration or hardware behavior.
- All writes use the existing hardware lock and native result/exit-code model.
- Settings import defaults to excluding VCP `60` input select and requires an explicit opt-in to include it.

## 6. Migration and compatibility

- The existing schema-v3 source map remains authoritative for Phase 1 input profiles; do not create a second profile file or duplicate monitor/input mappings.
- The one-time schema-v2-to-v3 migration remains read-only against `%APPDATA%\ControlMyMonitorWrapper\config.json` until the migration code is intentionally retired in a later, separately approved change.
- `switch`, `toggle`, cycle, `status`, and `reconcile` remain available throughout Phase 1.
- Existing Stream Deck buttons that launch bare `cmm.exe` continue to work. Existing legacy script or batch launchers are not supported operational paths; users regenerate named-profile buttons using the new thin launcher utility.

## 7. Quality and verification requirements

- Add unit tests for profile-command parsing, command compatibility, verification-flag conflicts, cycle ordering, desired-target persistence, JSON output, and generated launcher quoting/exit-code propagation.
- Keep hardware tests separate from unit evidence. Test input-profile behavior with fakes by default; use the existing safe real-hardware practices for manual confirmation.
- Confirm a named-profile launcher with a path containing spaces invokes the intended published `cmm.exe` and preserves its exit code.
- Run focused native CLI/core tests, the full solution test suite, PowerShell script tests for launcher generation, and `git diff --check` before declaring an implementation phase complete.

## 8. Explicit deferred decisions

- The exact Phase 2 schema for generic settings profiles is deferred until that phase is designed; it must not change or duplicate the Phase 1 input-profile source map.
- Whether the future thin PowerShell client is shipped as a module is deferred until the native JSON surface required by its cmdlets is stable.
- Daemon, tray, hotkey, MCP, and HTTP features remain outside this product spec.
