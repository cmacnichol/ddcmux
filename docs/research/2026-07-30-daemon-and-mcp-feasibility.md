# Research: daemon/service mode, monitoring/persistence, and an MCP/API endpoint

**Date:** 2026-07-30
**Status:** Research only — not a spec, not a plan, nothing committed to a phase
**Relates to:** `docs/specs/2026-07-29-native-cmm-design.md` §12 (Phase 2)

**Revision history**

- *Rev 1* — first pass. Recommended MCP be built into `cmm.exe` as `cmm mcp`, and deferred HTTP
  as unjustified.
- *Rev 2* — revised after the proposal to split external-facing surface into a separate,
  optionally-installed component that shells out to `cmm.exe`. That framing produces a better
  answer and **supersedes Rev 1's recommendation on where MCP lives** (§5). Rev 2 also records a
  blocking prerequisite Rev 1 missed: `--json` is advertised but unimplemented (§6).
- *Rev 3 (current)* — the API is confirmed **LAN-reachable**, not loopback-only. §8 rewritten
  accordingly: this changes the key from advisable to mandatory, adds a spawn-amplification concern
  that loopback did not have, and costs the "nothing needs elevation" property at install time.
  The `--json` gap is now tracked as **Task 22** in the Phase 1A plan.
- *Rev 4* — **Task 21 (daemon pipe probe) removed from the Phase 1A plan and cancelled outright**;
  `cmm.exe` is now dedicated to hardware control with no daemon functionality of any kind. §7
  rewritten with the full argument, including why a future daemon does not need it either.
  **Spec §12 amended to match the same day**, so plan, spec and research are consistent. The
  MCP/HTTP binary gets its own spec; §§3–5 and §8 here are its feasibility groundwork.

## Question

Is it feasible to add, optionally, to `cmm.exe`:

1. a daemon/service mode,
2. monitoring and persistence of monitor state,
3. an MCP/API endpoint to control monitor inputs (and possibly more later)?

And, per the follow-up: should the API be split into a **separate service installer** that calls
`cmm.exe` as needed — keeping `cmm` dedicated to hardware control — with a minimal API key on the
API, and MCP living in either component?

## Short answer

Feasible on all counts, and the split is the right call. Three findings shape the design:

- **Split by "who touches the hardware", and the proposed separation is correct.** `cmm.exe` keeps
  no listener, no autostart, no external SDK dependencies, and its measured ~215 ms hot path. Every
  outward-facing concern moves into a component you can decline to install.
- **But it still cannot be a Windows Service.** Session 0 isolation blocks DDC/CI, and *spawning
  `cmm.exe` does not escape Session 0* — a child inherits its parent's session. Both components must
  run in the user's session. The good news: a per-user scheduled task needs no elevation to install.
- **There is a prerequisite that does not exist yet.** `--json` is parsed and advertised in the
  usage text but **no command implements it**; all output is Spectre.Console markup. The
  machine-readable contract the split depends on has to be built first — now Task 22 in the Phase 1A
  plan.

The API being LAN-reachable rather than loopback-only is what makes the security design non-trivial;
§8 covers it.

## 1. What the codebase already provides

The Phase 1 design anticipated this work, and that anticipation holds up under inspection.

| Existing asset | Why it matters here |
|---|---|
| `Cmm.Core` has no Win32 and is the single implementation of all behaviour | Any caller — CLI, daemon, bridge — reaches the same code. No behaviour duplicated. |
| `IMonitorHardware` seam (`src/Cmm.Core/Identity/IMonitorHardware.cs`) | New logic is testable against `FakeHardware` without panels. |
| `HardwareLock` uses `Global\cmm-ddc-access` (`src/Cmm.Core/HardwareLock.cs`) | Cross-process, cross-session serialisation of the I2C bus already exists. Concurrent invocations cannot race, whoever launches them. |
| `ConfigFileLock` is separate from `HardwareLock`, deliberately | Config coordination between multiple writers is already solved and already documented as not holding the DDC mutex. |
| `desiredSource` persisted in config v3 (spec §5) | The persistence target for "what should be true" exists and is written on every `switch`/`toggle`. |
| Exit codes 0/1/2/3, specified and implemented (`Program.cs`, spec §6) | Half of a machine-readable contract already exists. |
| Source-generated JSON (`Config/CmmJsonContext.cs`) | The AOT-safe serialisation pattern any RPC or MCP payload needs is established in-repo. |
| Opportunistic reconciliation (spec §7, `ReconcileCommand`) | The *policy* a daemon would enforce is written and tested; a daemon changes only the trigger. |

`DaemonProbe` (plan Task 21, line 6715) is the last task of Phase 1A and is **not yet built** —
`src/Cmm.Cli/DaemonProbe.cs` does not exist; HEAD `ddf7b81` landed Task 20. See §7 for how the
proposed split changes its urgency.

## 2. Why it cannot be a Windows Service — and what "spawn `cmm.exe`" does not fix

DDC/CI here runs `EnumDisplayMonitors` → `GetPhysicalMonitorsFromHMONITOR` → `dxva2`
(`src/Cmm.Hardware/Win32/`). A `LocalSystem` service lives in Session 0, isolated from the
interactive desktop since Windows Vista; it has no meaningful display context, so enumeration returns
nothing and the physical-monitor handles every read and write depends on are never obtained.

**The delegation idea does not route around this.** A process created by a Session 0 service is
itself in Session 0, because a child inherits the parent's session. A service that shells out to
`cmm.exe` produces a `cmm.exe` that sees no monitors. Escaping requires `WTSQueryUserToken` +
`CreateProcessAsUser`, which needs `SeTcbPrivilege` and brings real complications: undefined
behaviour when no user is logged in, fast-user-switching ambiguity about *which* session, and a
network-reachable service that launches processes inside a user's desktop session — a
privilege-escalation-shaped surface, for no benefit over the simpler option.

**Therefore both components run in the user's session, started by a per-user Task Scheduler logon
trigger.** Worth noting: registering a per-user scheduled task **does not require elevation**, so
hardware control, MCP-over-stdio and autostart all install and run unelevated. The one exception is
the LAN firewall rule (§8), which is why that should be a separate opt-in installer action rather
than part of the base install.

"Separate installer" remains exactly the right word. "Service" does not.

## 3. The proposed split, assessed

The instinct is right, and for a stronger reason than optionality alone: it **removes an entire
class of risk from the hot path**. `cmm.exe` retains no listener, no autostart, no MCP/HTTP SDK
weight, its 4–8 MB single-file distribution and its measured ~215 ms `switch --no-verify` — all of
which are stated design values in spec §6 and §11. Rev 1's largest open risk was whether an MCP SDK
would inflate the hot-path binary; this split deletes that question rather than answering it.

### Split on residency *and* hardware access, not on API-vs-CLI

```
                          needs DDC/CI?
                   ┌──────────┴──────────┐
                  yes                    no
                   │                      │
        ┌──────────┴──────────┐           │
     resident?                │           │
   ┌─────┴─────┐              │           │
  yes         no              │           │
   │           │              │           │
cmm daemon   cmm switch/     ...     cmm-bridge.exe
(events,     status/list                (MCP + HTTP;
 §4)         (today)                     never touches
                                         hardware)
```

The bridge never opens a monitor handle, never takes `HardwareLock`, and holds no state that can go
stale. It translates external requests into `cmm.exe` invocations. Event monitoring is a *different*
question that stays on the `cmm` side, because it needs both residency and hardware (§4).

### Process-spawn per request is genuinely fine

The obvious objection is spawn overhead. The measurements say it does not matter:

| | Cost |
|---|---|
| AOT process startup (spec §2) | ~10–15 ms |
| `switch --no-verify` end to end (spec §6) | ~215 ms |
| `switch` with verification (spec §6) | ~1.2–1.4 s |

Spawn overhead is roughly 1–7% of the operation it wraps, against hardware costs that dominate
everything. And two properties come free:

- **`HardwareLock` already serialises concurrent invocations across processes**, so the bridge needs
  no queue, no mutex, and no awareness of the CLI or a daemon running alongside it.
- **Fresh enumeration per call is automatic.** Spec §12 mandates "a daemon must not cache handles or
  identity" — a spawn-per-request model cannot violate that rule even by accident. The architecture
  enforces the correctness constraint structurally.

### Costs, stated plainly

- Two binaries to version and keep in sync. Mitigated by the contract being explicit (JSON + exit
  codes) rather than implicit.
- MCP now requires installing the bridge, where Rev 1's `cmm mcp` would have worked from a single
  dropped exe. In practice MCP client config points at an absolute path either way, so the friction
  difference is small.
- The bridge must be kept honest about *not* growing hardware logic. `Cmm.Core` is referenced by
  the temptation, not by the bridge.

## 4. Monitoring and persistence — stays on the `cmm` side

Unchanged from Rev 1, and unaffected by the split: event-driven reconciliation needs residency *and*
hardware, so it belongs with `cmm`, not the bridge.

A hidden message-pump window handling `WM_DISPLAYCHANGE`, `WM_DEVICECHANGE`
(`RegisterDeviceNotification`), `WM_POWERBROADCAST`/`PBT_APMRESUMESUSPEND`, and
`WM_WTSSESSION_CHANGE` (`WTSRegisterSessionNotification`). Raw Win32, no WinForms or WPF, so
NativeAOT-compatible — and it **shares plumbing with Phase 1B**, which already commits to a raw Win32
layered topmost window for the wizard's identification overlay (spec §8).

**The principal risk remains a feedback loop.** Spike 2 measured a panel flickering in and out of DDC
reachability for ~3.8 s after a switch; Spike 3 measured a transient value nobody wrote. A naive
"on display event, reconcile" daemon reacts to the consequences of its own writes and fights panel
firmware — precisely what spec §7's retry logic exists to avoid. Any design needs a quiescent window
after its own writes, event coalescing, and reuse of the `NoSourceOnTarget` classification as a stop
condition.

Persistence mechanism is nearly free (`desiredSource` + `ConfigFileLock`). The open question is
*policy*: when a user runs `cmm switch` manually while a daemon holds a different `desiredSource`,
the manual action must win and the daemon must adopt it rather than reverting the user.

Two constraints any resident component inherits:

1. **All hardware work on one dedicated thread.** `HardwareLock.Dispose()` throws if released on a
   different thread than acquired it, by design — so a work queue on a single long-lived thread, not
   `Task.Run` per request.
2. **Never cache handles or identity** (spec §12). A long-lived process makes the temptation stronger
   and the consequence worse.

## 5. Where MCP should live — revised

**Recommendation: MCP goes in the bridge, not in `cmm.exe`.** This supersedes Rev 1.

1. **Cohesion.** MCP-over-stdio and HTTP are the same job — translate an external caller into a
   `cmm` invocation, apply safety guards, marshal the result. They share tool definitions, argument
   validation, output parsing and error mapping. Building them together is less work than building
   them apart.
2. **It preserves the stated principle** that `cmm` is dedicated to hardware control.
3. **It deletes a risk rather than managing one.** Rev 1's Spike B existed to measure whether the MCP
   SDK would inflate the hot-path binary. With the split, that question no longer applies.

Note that MCP-over-stdio needs **no residency**: the client spawns the bridge, talks over
stdin/stdout, and it exits on disconnect. So MCP works even if the HTTP listener is never enabled —
the bridge has two independent front-ends and installing it does not oblige you to run a listener.

### Practical notes on the C# SDK

- The official [`modelcontextprotocol/csharp-sdk`](https://github.com/modelcontextprotocol/csharp-sdk)
  reached v2.0.0, aligned to the 2026-07-28 spec, maintained with Microsoft.
- `ModelContextProtocol.Core` is the minimum-dependency package; the full `ModelContextProtocol`
  package adds hosting/DI; `ModelContextProtocol.AspNetCore` is only for HTTP transports.
- AOT compatibility is actively worked rather than merely claimed — see
  [issue #131 (Enable AOT Publish Test)](https://github.com/modelcontextprotocol/csharp-sdk/issues/131)
  and its CI job. Known caveat: tool parameter types need a `JsonTypeInfo`, i.e. source-generated
  serialisation — a pattern this repo already uses.
- Under stdio, **stdout is the protocol channel**; the SDK strips console loggers by default for
  this reason. The bridge must never write diagnostics to stdout.

## 6. Blocking prerequisite: `--json` does not exist

**`--json` is parsed and advertised but not implemented anywhere.** `ArgParser` sets the flag
(`src/Cmm.Cli/CommandContext.cs:34`), `Program.cs:80` documents it as "machine-readable output where
supported", and no command reads it — a repo-wide search for JSON handling in `src/Cmm.Cli/` returns
only the flag's own parsing. Every code path renders through `Reporter`, which emits Spectre.Console
markup with ANSI colour and box-drawing tables.

Two consequences:

1. **The split has a hard prerequisite.** A bridge shelling out today would have to scrape decorated
   tables — unacceptable as an interface. `--json` must be implemented for at least
   `switch` / `toggle` / `status` / `list` before the bridge has anything to talk to. This is small,
   well-bounded, and independently valuable (Stream Deck, scripting, diagnostics).
2. **The usage text currently overpromises.** "machine-readable output where supported" resolves to
   *nowhere*. Worth correcting regardless of whether any of this proceeds.

The interface between the two binaries is therefore: **JSON on stdout, human text on stderr, exit
codes 0/1/2/3.** Exit codes already exist and are already specified; the `SwitchReport` /
`SwitchOutcome` types are already the natural payload shape.

**Since implemented** (tracked as Task 22, added 2026-07-30 as a followup fix), covering all eight output-producing commands, stderr routing
for diagnostics, JSON error objects from `Program.Main`'s catch blocks, and a source-generated
serialisation context for AOT.

## 7. `DaemonProbe` (Task 21) is cancelled, not deferred

**Resolved 2026-07-30: Task 21 was removed from the Phase 1A plan.** `cmm.exe` carries no daemon
functionality — no pipe, no listener, no daemon awareness. The reasoning, in the order it has to
hold:

1. **The bridge does not need it.** It spawns `cmm.exe` rather than delegating over a pipe, and
   `HardwareLock` already provides the cross-process serialisation the pipe would have coordinated.
2. **A future event-monitoring daemon does not need it either.** This is the part worth stating
   carefully, because it is what turns "defer" into "cancel":
   - The probe's stated benefit was a fast path — returning the *command* in ~15 ms instead of
     ~600 ms. **Spec §12 already disclaims that as worthless**: "A daemon does not make switching
     faster… Phase 2 is justified by automation and correctness, not speed." The panel's link
     re-sync dominates either way.
   - The correctness benefit — two processes not racing the I2C bus — is `HardwareLock`'s job and
     is already implemented and tested. A CLI invocation during daemon work queues on the mutex and,
     on timeout, reports "Another cmm instance is using the monitors."
   - **Shared state belongs in `config.json`, not in an IPC transport.** `desiredSource` is already
     persisted on every `switch`/`toggle`, so a daemon learns about a manual switch by reading the
     file. That is a better coordination channel than a pipe: it survives restarts, needs no
     liveness handling, and is already covered by `ConfigFileLock`.
   - **A pipe cannot solve the case that actually matters anyway.** The daemon must handle
     externally-caused input changes — the user pressing the monitor's own physical buttons produces
     the same event storm and has no pipe to announce itself. Whatever quiescence logic handles that
     handles a CLI switch too, for free.
3. **The retrofit cost that justified building it early is gone.** Task 21's rationale was that
   adding it later means touching `switch`, `toggle` and `reconcile` again. With the daemon
   coordinating through config and the mutex, there is nothing to retrofit into those commands.

**Spec §12 was amended to match on 2026-07-30.** The probe is withdrawn there as well, Phase 2
daemon coordination is respecified onto `HardwareLock` and `config.json`, and §12 now states that the
MCP/HTTP surface belongs to a separate binary with its own spec. The other two Phase 1 cheap measures
are unaffected. Plan, spec and this research are consistent; §1–§11 of the spec are untouched.

## 8. API key and the HTTP listener — LAN-reachable

**Decision recorded 2026-07-30: the API is intended to be reachable from other devices** (phone
shortcuts, Home Assistant, another PC), not loopback-only. This is a materially larger design than
the loopback case and the differences are worth stating precisely.

### What the key does and does not buy

- **It does not defend against processes running as you.** Any such process can read the key file —
  as it can read `config.json`. This is the same trust boundary as the existing config; accept it
  rather than engineering around it.
- **It does defend against every other caller**, which under LAN exposure is the entire point.
  With loopback the key was a good-practice addition; here it is the only thing standing between
  the network and the monitors. **Mandatory, fail-closed, no "disable auth" switch.**
- **It still has to stop the browser.** A malicious page on any LAN device can reach the listener's
  LAN address as easily as `127.0.0.1`. A "simple" cross-origin POST is *sent* even though the
  response cannot be read — sufficient when the side effect is the goal, and here the side effect
  is changing what the user's screens display.

### The design

Core mechanism, ~40 lines, no dependencies beyond the BCL:

- 32 bytes from `RandomNumberGenerator`, base64url-encoded, written to `%APPDATA%\Cmm\api-key` on
  first run with an owner-only ACL. 256 bits makes brute force irrelevant.
- Required in a **custom request header** (`X-Cmm-Key`), never a query string — query strings leak
  into logs, history, referrers and proxy records.
- Compared with `CryptographicOperations.FixedTimeEquals`.
- **Reject any request carrying an `Origin` header**, and send no CORS headers at all. The custom
  header forces a CORS preflight for cross-origin browser requests, which an attacking page cannot
  satisfy without already knowing the key; `Origin` rejection closes the rest.
- A rotation path (`cmm-bridge key rotate`), because a credential that crosses a network needs one.

LAN exposure adds four requirements the loopback design did not have:

**1. The bind address is explicit opt-in and fails closed.** Default `127.0.0.1`; LAN listening
requires naming an address in config. Never bind `0.0.0.0` by default. The failure mode of getting
this backwards is a monitor-control API on a coffee-shop Wi-Fi.

**2. Rate-limit *before* authentication, and cap concurrent work.** This is the finding specific to
this architecture: each request spawns `cmm.exe` and takes `HardwareLock`. An unauthenticated flood
therefore costs process creation and monitor-bus contention — a resource amplification vector that a
loopback listener would never have faced. Requests must be rejected on a cheap path before anything
is spawned, and in-flight hardware work capped at one.

**3. The key crosses the wire in cleartext over plain HTTP.** Anyone able to observe the LAN captures
a permanent credential. Three options, none free:

| Option | Cost | Verdict |
|---|---|---|
| HTTPS, self-signed cert | Client trust friction — iOS Shortcuts is fussy, Home Assistant needs verification disabled | Most correct; worst usability |
| HMAC request signing (key never transmitted, nonce + timestamp for replay) | ~80 lines, and casual clients cannot easily produce a signature | Best security-per-byte; effectively rules out Shortcuts/curl |
| Plain HTTP, documented as trusted-LAN-only | Free | Defensible for this asset; must be a stated decision, not an accident |

The realistic assessment: the protected asset is "which input my monitors show", and an attacker
already sitting on the LAN is in a strong position regardless. Plain HTTP is defensible **if
recorded as a deliberate choice**. The design should not preclude TLS later — keep the listener
behind a config-selected scheme rather than hard-coding `http`.

**4. Windows Firewall — and this costs the unelevated property.** An inbound rule is required for
LAN reachability, and creating one needs administrator rights. Runtime stays unelevated; the
*installer* no longer does. This qualifies the claim in §2: hardware control, MCP-over-stdio and a
loopback listener are all fully unelevated, and only enabling LAN exposure requires an elevated
install step. Keeping that as a separate, opt-in installer action preserves the unelevated path for
everyone who does not want LAN access.

An access log also becomes worthwhile here (who called what, when) where it would have been noise on
loopback.

### Transport

ASP.NET Core supports NativeAOT (`CreateSlimBuilder`, .NET 8+), so a minimal-API host is viable in
the bridge. Because the bridge is a separate optional binary, its size and startup no longer trade
against `cmm.exe`'s hot path — which removes Rev 1's objection to HTTP on weight grounds.

## 9. Safety consideration specific to MCP

Giving an agent input-switching ability includes the ability to switch *this* PC's monitors to
another device — potentially removing the screen the user is watching the agent on, with recovery
requiring the monitor's physical buttons. Worth a deliberate guard rather than discovering it live:

- expose a plan-only / dry-run tool alongside the acting one;
- consider requiring an explicit flag for any operation that would leave zero monitors showing
  this PC;
- `list` and `status` are read-only and safe to expose freely.

Nothing here runs elevated: `cmm` and the bridge both run as the user, and a per-user scheduled task
installs without elevation (§2). Only opening the firewall for LAN access needs administrator
rights, and only at install time (§8).

With the API LAN-reachable, this guard stops being purely a courtesy. An agent reachable from
another device can strand the user's displays from off-machine, where recovery means walking over to
the monitor's physical buttons.

## 10. Unknowns worth a spike before any plan

Each is small and decisive, in the style of the spikes in spec §9.

| # | Question | Method | Decides |
|---|---|---|---|
| A | Can a Session 0 process see monitors at all? | Scheduled task running as `SYSTEM` invoking `cmm list`, output to a file | Confirms §2 empirically. Expected: sees nothing. |
| B | *(withdrawn — the split makes MCP SDK binary weight irrelevant to the hot path)* | — | — |
| C | How noisy are display/power events? | Log `WM_DISPLAYCHANGE`/`WM_DEVICECHANGE` during one `cmm switch`; count and time them | Debounce window and self-suppression policy (§4) |
| D | Does a long-lived process still enumerate correctly after sleep/resume and topology change? | Resident process re-enumerating on a timer across a sleep cycle, over hours | Whether re-enumeration alone suffices, as spec §12 assumes |
| E | Can a post-switch watch catch the ~10 s auto-return without fighting firmware? | Watch 15 s after a write to a dead input; assert it classifies `NoSourceOnTarget` and stops | Whether the headline daemon feature actually works |
| F | Does spawn-per-request hold up under burst? | Fire 20 concurrent bridge requests; assert `HardwareLock` serialises them and none fail | Whether the bridge needs its own queue after all |
| G | What does an *unauthenticated* flood cost? | Fire 200 keyless requests at the LAN listener; measure process spawns and monitor-bus contention | Where the rate limiter sits relative to auth (§8) — must be before any spawn |
| H | Do the intended clients tolerate a self-signed cert? | Try one request each from the actual clients (phone shortcut, Home Assistant, Stream Deck) | HTTPS vs documented plain-HTTP (§8 table) — decided by client reality, not preference |

## 11. Suggested sequencing, if this is ever picked up

Ordered so each step is independently shippable and each unblocks the next.

1. **Implement `--json`** — since done (Task 22). The prerequisite for everything below, and useful
   on its own for Stream Deck and scripting.
2. **`cmm-bridge.exe` with MCP over stdio only.** No listener, no autostart, no key, no firewall,
   fully unelevated. Highest value per unit effort; nothing resident.
3. **HTTP front-end on loopback**, with the key, custom header and `Origin` rules of §8. Still
   unelevated. Proves the whole request path before the network is involved.
4. **Enable LAN exposure** as a separate opt-in step: explicit bind address, pre-auth rate limiting,
   firewall rule, and a recorded decision on HTTPS vs plain HTTP. Gated on Spikes G and H.
5. **Event-monitoring daemon on the `cmm` side.** Gated on Spikes A, C, D, E. It coordinates through
   `config.json` and `HardwareLock`, not IPC — see §7 for why no pipe is needed.

Steps 3 and 4 are deliberately separate. Shipping the listener on loopback first means the LAN step
changes only binding, rate limiting and firewall — not the request path, the auth or the tool
surface.

## 12. Bottom line

The split is the right architecture, and it improves on Rev 1 by deleting a risk rather than
managing one: with all external-facing surface in a separately-installed binary, `cmm.exe` keeps its
single-file distribution, its ~215 ms hot path, and a total absence of listeners and autostart.
Splitting on *who touches the hardware* also puts event monitoring on the correct side — with `cmm`,
not the bridge — because it needs residency and hardware both.

Four things to carry into any future spec:

1. **"Service" is the wrong container and delegation does not rescue it** — a child process inherits
   Session 0. Both components run per-user, and everything except the LAN firewall rule installs
   unelevated.
2. **`--json` is a blocking prerequisite**, not a nicety. The contract the split depends on was
   advertised but unbuilt; it is now Task 22 in the Phase 1A plan.
3. **LAN exposure is the step that changes the security design**, not the API itself. The key becomes
   mandatory, rate limiting has to sit *before* authentication because spawn-per-request is an
   amplification vector, and cleartext-vs-TLS becomes a decision that must be recorded rather than
   defaulted into.
4. **The largest engineering risk is still in the daemon, not the API** — a resident process reacting
   to the ~3.8 s of DDC instability its own writes produce.

## Sources

- [modelcontextprotocol/csharp-sdk](https://github.com/modelcontextprotocol/csharp-sdk)
- [csharp-sdk issue #131 — Enable AOT Publish Test](https://github.com/modelcontextprotocol/csharp-sdk/issues/131)
- [Impact of Session 0 Isolation on Services and Drivers in Windows](https://learn.microsoft.com/en-us/previous-versions/windows/hardware/design/dn653293(v=vs.85))
- [GetPhysicalMonitorsFromHMONITOR](https://learn.microsoft.com/en-us/windows/win32/api/physicalmonitorenumerationapi/nf-physicalmonitorenumerationapi-getphysicalmonitorsfromhmonitor)
- [EnumDisplayMonitors](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumdisplaymonitors)
- [ASP.NET Core support for Native AOT](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/native-aot?view=aspnetcore-10.0)
