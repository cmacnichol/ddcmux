# Design: Native `cmm.exe` — Monitor Source Switching

**Date:** 2026-07-29
**Status:** Approved; Phase 1A complete; Phase 1B implementation complete with published-overlay visual verification pending. Phase 2 (daemon) not started.
**Supersedes:** the PowerShell module as the primary interface (module retained during transition)
**Amended:** 2026-07-30 — §6, §7 and §12.
§12: the Phase 1 named-pipe probe is withdrawn and cancelled, Phase 2 daemon coordination moves from
IPC to the existing mutex and config file, and the MCP/HTTP surface is placed in a separate binary
with its own spec.
§6: a bare `cmm.exe` cycles to the next source (the Stream Deck cannot pass arguments), help becomes
explicit only, and a first run with no profile routes to `setup` without touching hardware.
§7: adds the `NotMapped` outcome, closing a gap where a configured monitor with no input mapped to
the requested source was left out of the report entirely.
Nothing in §1–§5 or §8–§11 changes.

## 1. Problem

Switching monitor inputs is the core job, and today it is slow and manual.

The PowerShell module was rewritten earlier the same day to remove NirSoft's
`ControlMyMonitor.exe` and address monitors by EDID serial, taking a toggle from ~10–15s to
~852ms. That fixed correctness and most of the latency, but three problems remain:

1. **Setup is manual.** Discovering which monitor is which, and which input corresponds to which
   device, is done by hand. There is no guided flow.
2. **Distribution requires PowerShell 7**, a module install, and a runtime `Add-Type` compile.
3. **The implementation spans three languages** (`.psm1` → `Add-Type` → `.cs` → Win32), with one
   of them compiled at runtime. That seam is awkward to test and maintain.

The user confirmed all four drivers matter: guided discovery UX, press latency, distribution, and
maintainability. That combination justifies a rewrite rather than further incremental tuning.

## 2. Measured baseline

All figures measured on the target machine (2× AOC Q27G2G4, 1× Samsung Odyssey G95NC,
Radeon RX 7900 XTX) on 2026-07-29.

| Component | Cost | Removable by a rewrite? |
|---|---|---|
| `pwsh.exe` startup | ~170 ms | Yes — native is ~10–15 ms |
| Module import + `Add-Type -Path` | ~63 ms | Yes |
| First CIM/WMI call in a fresh process | ~200 ms | Yes — read EDID via registry/CCD instead |
| DDC/CI read, 3 monitors × 1 code | 195 ms | No — hardware |
| DDC/CI write, 3 monitors × 1 code | 197 ms | No — hardware |
| Resolve all monitor identities (warm) | 16 ms | — |

Roughly **430ms is interpreter/runtime overhead** and **~400ms is I2C round-trip time**. A language
change alone therefore buys about 2x, not 10x. The data model (§5) removes the planning read, and
parallelism may cut the rest (§9, Spike 1) — but see §6 for honest end-to-end figures once
verification is included. Latency is a real but secondary benefit of this rewrite.

Two further measurements that shaped the design:

- Reading one VCP code via NirSoft `/sjson` cost ~3,450 ms per monitor because it scans every code
  the panel exposes (27 here) at ~120 ms each. A native single-code read costs ~61 ms.
- Three `/sjson` processes in parallel took 8,829 ms against 8,894 ms sequential — within 0.7%.
  That measured *separate processes each doing a full scan*, which is not the same question as
  per-monitor single-code reads on threads — but Spike 1 (§9) has since tested the narrower question
  directly and found DDC/CI serialises globally too. Both results agree: no parallelism is available.

## 3. Decisions

| Decision | Choice | Rationale |
|---|---|---|
| Shape | One-shot CLI with a `setup` wizard subcommand | Simplest to build, test and ship; nothing resident to go stale; Stream Deck points straight at the exe |
| Language | C# with NativeAOT | The Win32 interop is the risky part and already exists, debugged and verified, in `CmmNative.cs`; Spectre.Console for the TUI; xunit for tests; single self-contained exe |
| Identity | EDID serial, resolved to the live display at call time | `\\.\DISPLAYn` is a renumbering ordinal; power and topology events change it |
| Data model | Device/source oriented; profiles derived | Matches the goal directly: switch every monitor to the input carrying a named device |
| Discovery | Label from DDC capabilities; opt-in probe | MCCS has no standard "is input X live" query, so labels must be asked for, not detected |
| Verification | **On by default**, with bounded retry | The user requires guaranteed profile support and self-correction |

### Reversal recorded

The PowerShell rewrite shipped with verification **off** by default, on the theory that a panel
switched away from this PC is unreachable, making verification failures misleading. That theory was
wrong: the user confirmed the DDC link survives an input switch provided the original connection
stays powered and connected, and that the former executable could switch inputs back.

The v1 verification failures have three proven causes, any one of which was sufficient: three
aliases collapsed onto one panel with mutually contradictory targets; a 5 s read timeout shorter
than the 8.8 s the read actually needed; and — found later, in Spike 3 — a panel auto-returning from
a target input that had no live source, which makes verification fail legitimately (§7).
Verification is therefore on by default here, with an outcome taxonomy that distinguishes those
cases instead of logging all of them as failures.

Spike 3 has since confirmed that Windows *does* keep the display in the CCD active-path set during
an input switch, so the handle path holds and `status`/`reconcile` can reach monitors currently
showing another device. See §9.

## 4. Architecture

```
src/
  Cmm.Cli        command parsing, output, Spectre.Console wizard
     |
  Cmm.Core       identity, source map, switch planning, config load/save/migrate.
     |           No Win32. Fully unit-testable. Single implementation of all
     |           behaviour - the Phase 2 daemon calls exactly this (§12).
     |  IMonitorHardware   <-- primary seam
  Cmm.Hardware   CCD (QueryDisplayConfig) + dxva2 (DDC/CI) + EDID.
                 Ports legacy/ControlMyMonitor/CmmNative.cs.
legacy/          the PowerShell implementation, retained during transition
```

The PowerShell module now lives under `legacy/` and remains functional throughout Phase 1. Its
`CmmNative.cs` is the source that `Cmm.Hardware` ports; see `legacy/README.md` for the interop
fixes it carries.

`IMonitorHardware` exists because DDC/CI cannot be tested in CI — it needs real panels. Everything
above the seam is testable against a fake.

```csharp
interface IMonitorHardware {
    IReadOnlyList<DiscoveredMonitor> Enumerate();
    VcpReading  Read(MonitorRef m, byte code);
    bool        Write(MonitorRef m, byte code, uint value);
    InputCaps   GetSupportedInputs(MonitorRef m);
}
```

### Identity resolution chain

```
EdidSerial
  -> EDID identity (registry / WMI), joined on port UID
  -> CCD QueryDisplayConfig
  -> \\.\DISPLAYn
  -> EnumDisplayMonitors + GetMonitorInfo  -> HMONITOR
  -> GetPhysicalMonitorsFromHMONITOR       -> physical handle
```

Resolution **throws** when a name cannot be resolved. It must never fall back to another monitor.
NirSoft's executable silently substituted the first enumerated monitor for any unrecognised
monitor string, returning a success exit code with the wrong panel's data; that behaviour caused
every stale alias to read and write the wrong display while reporting success.

### Interop requirements carried over from the verified implementation

- Delegates passed to `EnumDisplayMonitors` must be held in a local and kept alive past the call.
  An inline lambda can be collected mid-enumeration, which manifested as `Open()` intermittently
  returning `IntPtr.Zero` (~1 in 60) and as a phantom extra display path.
- `Open()` retries 3× with a 20ms gap; opening a physical monitor fails intermittently even on a
  healthy display. After the retry, 360 consecutive opens succeeded.
- Skip CCD paths with an empty source name, and collapse duplicates by GDI name.
- VCP codes are hexadecimal (`60` = 0x60 input select, `10` = 0x10 brightness); input *values* are
  decimal (15 = DP1, 17 = HDMI1, 18 = HDMI2).

## 5. Data model

Sources (devices) are primary. Profiles are derived from the source map, not maintained by hand.

```json
{
  "schemaVersion": 3,
  "sources": ["This PC", "Work laptop"],
  "desiredSource": "This PC",
  "monitors": [
    {
      "alias": "TopLeft",
      "edidSerial": "1002",
      "model": "Q27G2G4",
      "uid": 268,
      "inputs": [
        { "value": 17, "label": "This PC" },
        { "value": 18, "label": "Work laptop" },
        { "value": 15, "label": null }
      ]
    }
  ]
}
```

`label: null` records that an input exists but carries nothing — distinct from not knowing about
it. `desiredSource` supports opportunistic reconciliation (§7). `sources` is the canonical label
list that the wizard's picker offers; the per-input `label` values must all appear in it, and
`doctor` treats any that does not as an error.

### Migration from the existing v2 config

Existing profiles already encode the source map; inverting them is lossless:

```
Work: TopLeft=18, TopRight=18, Main=17      TopLeft : 17 -> Home, 18 -> Work
Home: TopLeft=17, TopRight=15, Main=15  =>  TopRight: 15 -> Home, 18 -> Work
                                            Main    : 15 -> Home, 17 -> Work
```

Profile names become source labels, renameable in the wizard. Monitor identity (serial, model, uid)
carries over unchanged. Two guards, which report rather than guess:

- a profile assigning one monitor more than one input value
- two profiles claiming the same input value on the same monitor

Migration reads the module's `%APPDATA%\ControlMyMonitorWrapper\config.json` and writes
`%APPDATA%\Cmm\config.json`. The old file is left untouched so the PowerShell module under `legacy/`
keeps working during transition. The two stores can drift; the transition period should end with
picking one, at which point `legacy/` can be deleted.

## 6. CLI surface

```
cmm                              cycle to the next source (no arguments)
cmm switch <source>              plan + write, then verify
cmm toggle <sourceA> <sourceB>   read 1 monitor, write, verify
cmm status                       read all, report drift
cmm reconcile [source]           read all, fix any off-target
                                 (source defaults to desiredSource in config)
cmm setup                        guided TUI wizard
cmm list                         identity only, no DDC reads
cmm doctor                       validate config
cmm selftest                     non-destructive hardware check (brightness only)
cmm get <mon> <vcp>              raw escape hatch
cmm set <mon> <vcp> <value>      raw escape hatch
cmm help                         usage (also --help, -h)

--no-verify                      available on switch/toggle for the fastest press
```

### The no-argument default (amended 2026-07-30)

**A bare `cmm.exe` cycles to the next source.** The Stream Deck cannot pass arguments to the program
it launches, so a button must work with nothing after the exe name. This was originally specified as
printing usage; §11's "Stream Deck points directly at the exe" is only true if the bare invocation
does the work.

Cycling advances to the next entry in the ordered `sources` list (§5), wrapping. With two sources
this is exactly `toggle`, which is the case that matters; with three or more it round-robins. It
reuses `toggle`'s one-monitor read to determine the active source, so it costs the same ~61 ms. When
the active source cannot be determined — unreadable, or an input value no source claims — it targets
`sources[0]`, matching `toggle`'s existing behaviour rather than inventing a second rule.

**Help is therefore explicit only.** `--help`, `-h` and `cmm help` all print usage; no-args no longer
falls through to it.

**A first run with no saved profile routes to `setup` and writes nothing to hardware**, rather than
failing with a confusing unknown-source error. `list`, `doctor`, `get` and `set` are exempt from the
profile requirement — they work against hardware directly and are what a user runs to diagnose a
missing config.

Two consequences worth stating plainly:

- **Bare `cmm.exe` changes the user's displays**, including when double-clicked in Explorer. This
  inverts the safest-thing-by-default convention. It is mitigated by the action being reversible by
  running it again, and by the first-run guard above: an unconfigured `cmm.exe` prints the setup
  message instead of switching, so the genuinely confused case is already covered.
- **The `.bat` wrapper is now redundant in fact as well as in principle** (§11). Stream Deck points
  at `cmm.exe` with an empty argument list.

Two latency consequences of the device model:

- **Planning performs no reads.** Writing VCP 60 the value it already holds is a no-op for the
  panel, so no read is needed to decide what to write. Saves ~195 ms.
- **`toggle` reads exactly one monitor** to determine the active source, because the source map
  maps an input value back to a device. Saves ~130 ms versus reading all monitors.

### Honest latency expectations

All figures measured, not projected. DDC/CI does not parallelise (§9, Spike 1), so cost is ~61 ms
per operation, sequentially, always.

| Command | Write | Verify poll | Process lifetime |
|---|---|---|---|
| `switch --no-verify` | 183 ms | — | **~215 ms** |
| `switch` (default) | 183 ms | ~600–900 ms | **~1.2–1.4 s** |
| `toggle` (default) | 61 + 183 ms | ~600–900 ms | **~1.3–1.5 s** |

Verified switching is therefore *slower* in wall-clock process time than today's 852 ms unverified
PowerShell path. That is not the regression it appears to be, because of a distinction worth stating
explicitly:

**Nothing waits for the process to exit in the macro case.** The launcher fires and forgets, and what
the user perceives is the monitor physically switching — 600–900 ms before it even reports the new
input (§9, Spike 2), which is hardware and identical whatever issues the write. Verification extends
*process lifetime*, not perceived latency. It is effectively free for a Stream Deck press.

`--no-verify` therefore exists for interactive use, where the shell prompt is genuinely blocked, and
for command chaining. It is not the recommended default.

The rewrite's value is **guarantee, guided setup, distribution and maintainability**. Latency
improves only in the unverified path (852 ms → ~215 ms, roughly 4x). This is stated plainly because
§2's component table invites the opposite conclusion.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | all monitors reached the target (or were already correct) |
| 1 | partial — at least one `Failed` |
| 2 | config or usage error |
| 3 | no monitors / hardware unavailable |

## 7. Guaranteed switching

```
1. plan            config + enumerate                    ~15 ms
2. write           all targets, sequentially              61 ms x monitors changed
3. re-enumerate    refresh handles                        ~15 ms
4. verify          poll until each target reads correct   ~600-900 ms for VCP 60
                                                          ~61 ms for brightness etc.
5. retry           only what missed, max 2 attempts
6. report          per-monitor outcome
```

Step 3 is mandatory. A monitor re-syncing its video link can drop and re-add the display, which
invalidates any handle held across the write. Verification must re-enumerate rather than reuse
handles obtained before step 2.

Step 4 has no fixed settle wait — the poll *is* the wait. Two measured properties govern it (§9,
Spike 2):

- **The poll window is per-VCP-code.** Brightness reads back correctly on the first attempt;
  input select takes 600–900 ms. A single global constant would be wrong for both.
- **A failed read is not a mismatch.** During an input switch the panel stops answering DDC entirely
  for ~800 ms, then flickers in and out for ~3.8 s. An unreadable read means "poll again"; only a
  successful read of a *different* value is a mismatch. Conflating the two is a proven cause of the
  previous implementation's spurious failures.

Verification stops at the first correct read rather than waiting for full stability (~3,850 ms).
Waiting for stability would nearly quadruple the cost and still not catch an auto-return, which
happens at ~10 s.

### A monitor cannot be pinned to an input with no live source

Measured in Spike 3 (§9). After writing input 18 to a panel whose HDMI 2 had nothing attached, the
read-back sequence over 20 seconds was:

```
18, 18, 18, 18, 15, x, x, x, 17, 17, 17, 17, 17, 17, 17, 17, 17, 17, 17
 |__ accepted __|  |_ scanning _|  |____ returned to 17 unaided ____|
```

The panel accepted the write, found no signal, auto-scanned its inputs — transiently reporting a
value that was never written — and restored its previous input after roughly 10 seconds.

Three requirements follow:

1. **Retry must detect an auto-return and stop.** Writing again would fight the monitor's firmware
   indefinitely. An auto-return is distinguishable from a failed write because the target value was
   observed before it reverted.
2. **A transient read must not be treated as definitive.** Mid-scan the panel reported an input
   nobody asked for. Verification polls until the value is stable, and never concludes from a single
   sample.
3. **Verification timing is a trade-off, not a constant.** Verifying at ~1.5 s reads the written
   value and reports success; verifying at ~10 s reads the reverted value and reports failure. Both
   readings are accurate — the monitor changed state in between. Fast verification therefore cannot
   detect a bounce, and `switch` accepts that: the bounce is caught later by `desiredSource`
   reconciliation on the next invocation (§7), or immediately by the Phase 2 daemon (§12).

### Outcome taxonomy

| Outcome | Meaning | Logged? |
|---|---|---|
| `AlreadyCorrect` | no write needed | no |
| `Applied` | wrote, verified stable | no |
| `Recovered` | missed, retried, then verified | no |
| `NoSourceOnTarget` | write accepted, then the panel auto-returned — the target input has no live source | warn only |
| `Failed` | write never took effect after retries | yes |
| `Absent` | not enumerable (powered off / disconnected) | warn only |
| `NotMapped` | configured, but no input on this panel is mapped to the requested source | warn only |

`Absent`, `NoSourceOnTarget` and `NotMapped` are deliberately not failures. A powered-off monitor is
not a fault, a dead target input is a fact about the user's cabling rather than a software error, and
a source mapped on only some monitors is frequently intentional (§8). Treating such cases as failures
is how the previous version produced 766 lines of log noise.

**Every configured monitor appears in the report, with a reason.** This is the accounting guarantee
the source model depends on: `switch` walks the monitors named in the config — not the live set — so
each one ends the command either written and verified, or explained. `NotMapped` (added 2026-07-30)
closes the one gap in that guarantee. It was previously computed by the planner and never surfaced,
which meant a monitor with no mapping for the requested source was silently left showing whatever it
had while the command reported complete success — a split profile indistinguishable from a whole one.

Note what this does and does not promise. It guarantees *visibility*, not that every panel reaches
the same source: a monitor that physically cannot reach a device will always be `NotMapped`, and that
is a correct outcome rather than an error. `doctor` is where partial mapping is judged intentional or
not.

### Opportunistic reconciliation

A one-shot CLI cannot watch for a monitor returning. Instead `desiredSource` is persisted on every
`switch`/`toggle`. Any later `cmm` invocation reconciles monitors that were `Absent` at switch
time, so a monitor that was powered off is corrected on the next press without a daemon.

## 8. Guided discovery (`cmm setup`)

Monitors are walked in desktop order (left to right, top to bottom), which makes positional aliases
suggest themselves.

```
Monitor 2 of 3                            [####------]
+----------------------------------------------------+
| Q27G2G4   serial 1002   1920x1080 @ 1640,-1080     |
| > showing a full-screen marker on this monitor now |
+----------------------------------------------------+
  Alias                 [ TopLeft            ]  (suggested)
  Inputs it supports:
    17  HDMI 1   <- this PC is here
    18  HDMI 2   [ Work laptop      v ]   <- pick or add
    15  DP 1     [ (not connected)  v ]
  [t] test an input   [Enter] next   [b] back
```

The identification overlay is a raw Win32 layered topmost window sized to the monitor's bounds — no
WinForms or WPF dependency, NativeAOT-compatible. A DDC brightness flash is the fallback when a
monitor has no Windows screen.

**This PC's own input is free information**: any monitor answering over DDC/CI is by definition
connected here, so its current VCP 60 value is this PC's input. Only the other inputs need labels.

**Source labels are picked from a maintained list, never free-typed.** The device model depends on
the identical label string across monitors; "Work laptop" / "work laptop" / "Laptop" would make
`cmm switch "Work laptop"` silently touch one monitor and skip the rest. This is a correctness
constraint expressed through the UI.

**Optional probe.** `[t]` switches one monitor to a chosen input and reverts after a countdown,
with a warning. One monitor at a time, never all of them, so the wizard stays visible.

Spike 3 de-risked this considerably: probing an input with no live source is self-recovering, because
the panel auto-scans and restores its previous input unaided within about 10 seconds (§7). The probe
should still revert explicitly rather than relying on that, but the failure mode is far milder than
assumed — and the probe doubles as a way to *detect* a dead input, since an auto-return is itself the
answer to "is anything plugged into this?"

**Capabilities fallback chain**, because capability strings are inconsistent between vendors:
parse `vcp(60(...))` → else VCP 60's maximum value → else offer the standard MCCS set
(15/16/17/18) plus manual entry.

`doctor` warns when a source is mapped on only some monitors — sometimes intentional, sometimes a
typo.

## 9. Spikes

Each resolves a specific design parameter and is small. Run in this order.

1. **Does DDC/CI parallelise across threads?** — **DONE, 2026-07-29. It does not.**

   One task per monitor, each with its own handle, single-code reads and writes, averaged over 8
   rounds:

   | Measurement | Sequential | Parallel | Speed-up |
   |---|---|---|---|
   | Read VCP 0x10, 3 monitors | 182.9 ms | 183.9 ms | 0.99x |
   | Write VCP 0x10, 3 monitors | 182.1 ms | 183.5 ms | 0.99x |

   Control: 3 threads against a *single* panel took 182.0 ms versus 61.1 ms for one read — exactly
   3x, confirming the harness measures real serialisation rather than noise. Cross-monitor
   parallelism produced the identical figure, so the DDC/CI stack serialises **globally**, not
   per-monitor, even across different GPU outputs.

   **Consequence: no threading in the hardware layer.** One DDC operation costs ~61 ms and that is
   the atomic unit; total cost is 61 ms x number of operations. The only remaining lever is issuing
   *fewer* operations, which is what §6's two decisions do. All earlier "parallel" projections in
   this document were removed.

2. **How long is the settle before a read-back is trustworthy?** — **DONE, 2026-07-29.**

   Poll cadence is bounded below by the ~61 ms cost of a read itself, so the spec's original "50 ms
   intervals" was unachievable; effective granularity is ~61–70 ms.

   | VCP code | First correct read | Reliably stable |
   |---|---|---|
   | 0x10 brightness (no link re-sync) | 62–75 ms — correct on the first read | immediate |
   | 0x60 input select, to a live source | **581–889 ms** (mean 714) | **~3,850 ms** (3,823–3,868) |
   | 0x60 input select, to a dead source | 855–873 ms (mean 861) | n/a, auto-returns (§7) |

   The read sequence during an input switch was, for example:

   ```
   x,x,x,x,x,x,x,x,x,x,x,x,x,17,17,17,x,...,x,17,x,x,x,x,17,17,x,...,x,17,17,17,17,17,17
   ```

   **The `x` entries are read *failures*, not wrong values.** The panel stops answering DDC during
   the re-sync and continues flickering in and out for roughly 3.8 s. This yields two hard
   requirements, both of which the previous implementation violated:

   - **A failed read must never count as a mismatch.** It means "poll again". v1 recorded an
     unreadable value as `$null` and concluded failure — a fourth proven cause of its error log.
   - **The settle window is a property of the VCP code, not a global constant.** Brightness needs a
     single read; input select needs a poll window of ~900 ms. v1's fixed 3,000 ms sleep was both
     wasteful for brightness and *shorter* than the 3,850 ms stability point for input select.

   Verification polls until a correct read, not until stability: ~900 ms rather than ~3,850 ms.
   Waiting for stability would nearly quadruple the cost and still not catch an auto-return, which
   occurs at ~10 s (§7).
3. **Does a switched-away monitor stay in the CCD active-path set?** — **DONE, 2026-07-29.**

   Switched serial 1002 (secondary, deliberately not the primary) from input 17 to 18 and observed
   for 20 s at 1 s intervals. Results over 19 polls:

   | Check | Result |
   |---|---|
   | Target absent from the CCD active set | 0 / 19 — it never left |
   | `Open()` failed while switched away | 0 / 19 |
   | VCP 60 unreadable | 3 / 19, confined to the input-transition window |
   | Other monitors renumbered | 0 / 19, confirmed by final state matching baseline |
   | Revert | succeeded on the first attempt |

   **Conclusions.** A switched-away monitor remains enumerable, openable, readable and writable, so
   `status` and `reconcile` can see monitors currently displaying another device; the §6 asymmetry
   concern was unfounded. Input switching alone does **not** renumber `\\.\DISPLAYn` — the observed
   drift from `DISPLAY1/2/3` to `DISPLAY17/18/19` must come from power cycling, driver restarts or
   cable changes, not from switching.

   The spike also discovered the auto-return behaviour documented in §7, which was not what it set
   out to test and which materially changed the verification design.

Two risks to verify in the first hour, both cheap: Spectre.Console's NativeAOT compatibility
(recent versions support it; if not, hand-rolled console output suffices here), and
capabilities-string parsing across both panel makes present on the target machine.

## 10. Testing

`Cmm.Core` is unit-tested against `FakeHardware`, which simulates the failure modes actually
observed rather than invented ones:

- a monitor that misses the first write then takes the second → asserts `Recovered`
- a monitor that never converges → asserts `Failed`, and that it is logged
- a powered-off monitor → asserts `Absent`, warned, not logged as a failure
- **a monitor that accepts the write then auto-returns** → asserts `NoSourceOnTarget`, and
  critically that retry *stops* rather than fighting the panel's firmware indefinitely
- **a monitor reporting a transient value nobody wrote** mid-scan → asserts verification polls
  instead of concluding from a single sample
- **a monitor whose reads fail intermittently during a switch** → asserts a failed read is treated as
  "poll again" and never as a mismatch, which is the distinction v1 got wrong
- **a brightness write versus an input-select write** → asserts the poll window is chosen per VCP
  code, not from one global constant
- intermittent `Open()` failure → asserts the 3× retry
- handles invalidated after a write → asserts verification re-enumerates
- the real v2 `config.json` as a golden-file migration test, including both conflict guards
- source-label consistency: a mismatched label must be reported, not silently skipped

`Cmm.Hardware` is not unit-tested; it requires real panels. `cmm selftest` covers it against real
hardware using **brightness (VCP 0x10) only**, snapshotting and restoring original values. This is
the pattern that allowed the PowerShell rewrite to be validated without touching inputs, and it
exists because input-select testing risks stranding displays.

## 11. Distribution

```
dotnet publish -r win-x64 -c Release /p:PublishAot=true
```

One `cmm.exe`, roughly 4–8 MB, no prerequisites — no PowerShell 7, no module install, no runtime
compile, no execution-policy friction. Stream Deck points directly at the exe; the `.bat` wrapper
is no longer needed.

Log at `%APPDATA%\Cmm\cmm.log` with a size cap and rotation.

## 12. Phasing

### Phase 1 — one-shot CLI (this spec)

Everything in §4–§11, plus two cheap measures that capture much of what a daemon would provide:

- **A named mutex around all hardware access.** A rapid double-press otherwise spawns two processes
  racing the same I2C bus, and DDC/CI is flaky enough under contention to matter (~1 in 60 open
  failures were measured on an idle bus). Second instance waits briefly, then exits reporting busy.
- **A documented Task Scheduler resume trigger** running `cmm reconcile`. Monitors frequently return
  on the wrong input after sleep or a power cycle. A trigger on system resume and workstation unlock
  captures most of the wake-correction value with nothing resident.

*(Amended 2026-07-30 — a third measure, a named-pipe probe on `switch`/`toggle`, was specified here
and has been withdrawn. See the amendment note below.)*

### Phase 2 — optional daemon mode, same binary (deferred)

```
cmm daemon run
cmm daemon install | uninstall | status
```

**The one-shot commands are unchanged and unaware of the daemon.** `switch`, `toggle` and
`reconcile` always execute in-process; there is no interception, no delegation and no IPC. Two
mechanisms that already exist do the coordinating:

- **`HardwareLock`** — the `Global\` named mutex of Phase 1 — serialises DDC/CI access across every
  process. A CLI invocation issued while the daemon is working queues on it, and reports busy on
  timeout. Nothing races.
- **`config.json`** is the shared state. `desiredSource` is already persisted on every
  `switch`/`toggle` (§5), so the daemon learns about a manual switch by reading the file. This is a
  better channel than IPC: it survives restarts on both sides, needs no liveness handling, and is
  already covered by the config lock.

`Cmm.Core` remains the single implementation of all behaviour. The daemon adds only an event loop
for display and power events, and a work queue. No behaviour is duplicated, which is what makes the
decision deferrable at near-zero cost.

**Amendment, 2026-07-30 — the named-pipe probe is withdrawn from Phase 1 and cancelled.** It was
specified so that `switch`/`toggle` could delegate to a daemon when one was listening, making Phase 2
purely additive. Three things retired it:

1. **Its only benefit was the fast path, which this document already argues is worth nothing** — see
   "A daemon does not make switching faster" below. Returning the *command* in ~15 ms does not move
   the moment the panel switches.
2. **The correctness benefit is `HardwareLock`'s, not the pipe's**, and that shipped in Phase 1.
3. **A pipe could not have solved the case that matters.** The daemon must cope with input changes it
   did not cause — the user pressing the monitor's own buttons produces the same event storm with no
   pipe to announce itself. Whatever quiescence logic handles that handles a CLI switch for free.

The retrofit cost that justified building it early therefore does not exist: with the daemon
coordinating through the mutex and the config file, there is nothing to add to the commands later.
`cmm.exe` is dedicated to hardware control — no pipe, no listener, no daemon awareness of any kind.

**Outward-facing surface is out of this spec entirely.** An MCP server and an HTTP API were
considered for `cmm.exe` and deliberately placed in a **separate, optionally-installed binary** that
invokes `cmm.exe` as a child process and consumes its `--json` output. That keeps this binary free of
listeners, network dependencies and autostart, and preserves the single-file distribution of §11 and
the ~215 ms hot path of §6. It gets its own spec; feasibility groundwork is in
`docs/research/2026-07-30-daemon-and-mcp-feasibility.md`.

**The one genuinely daemon-shaped feature is event-driven reconciliation**, and Spike 3 strengthened
the case for it. Two situations resolve themselves seconds or minutes after a command has already
returned, and a one-shot process is gone by then:

- a monitor that was `Absent` at switch time powering back on
- a panel auto-returning from an input with no live source (§7), which happens ~10 s after the write
  is acknowledged and cannot be caught by verification fast enough to keep a press responsive

Neither has a non-resident substitute beyond "fix it on the user's next invocation".

**A daemon must not cache handles or identity.** It should re-enumerate per operation exactly as the
one-shot does. Caching saves ~15–30 ms against a physical switch that takes 600–900 ms before the
panel even reports its new input (§9, Spike 2), while introducing
stale-handle and stale-identity bugs across topology changes — which is precisely where the previous
implementation's defects lived. The performance argument is worth less than the correctness risk.

**A daemon does not make switching faster.** The panel's link re-sync dominates, so the screen
changes at the same moment either way. A daemon returns the *command* in ~15 ms instead of ~600 ms;
it does not change when the monitor actually switches. Phase 2 is justified by automation and
correctness, not speed.

Deferred to Phase 2 with the daemon: tray icon, current-source display, and global hotkeys — the
last being marginal here because Stream Deck already provides the trigger.

## 13. Out of scope

Deliberately excluded to keep this to one implementable spec:

- A windowed GUI. The TUI wizard plus a Win32 identification overlay is sufficient.
- Named profiles of arbitrary VCP codes (brightness presets and similar). The source model covers
  input switching; `cmm get`/`set` remains as the escape hatch.
- Monitor power control, settings export/import, and arm64 builds. Not required by the stated goal.
- Automatic detection of which inputs carry a live signal. MCCS provides no standard query; the
  wizard asks instead.

## 14. Non-goals inherited as constraints

- Never resolve a monitor by guessing. Unresolvable input is an error.
- Never persist `\\.\DISPLAYn` as identity.
- Never treat an absent monitor as a failure.
- Never test input switching on all monitors at once.
