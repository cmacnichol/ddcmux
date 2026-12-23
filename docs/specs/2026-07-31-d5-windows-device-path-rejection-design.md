# D5 Windows device-path rejection design

> **D6 supersession:** D5's two-prefix rejection was incomplete. Override mode now accepts only
> local DOS-drive absolute paths and rejects all UNC, NT object-manager, and device forms before
> any `Path` API. No-override production defaults remain unchanged.

## Purpose

D4's lexical containment policy can be bypassed when Windows device namespace paths retain a
prefix such as `\\?\` or `\\.\`. A device path that names the real Application Data directory
does not begin with the ordinary AppData string, so the containment check can accept it. Runtime
configuration overrides do not need device namespace support and must reject it fail closed.

## Resolution contract

Before `Path.IsPathFullyQualified`, `Path.GetFullPath`, Application Data containment, or common
ancestor analysis, `CommandPaths` inspects each non-blank override for a Windows device namespace.
For detection only, forward slashes are treated as backslashes. Any value whose normalized prefix
is `\\?\` or `\\.\` is rejected with `ConfigException`.

This single prefix rule covers extended drive paths, extended UNC paths, Volume GUID paths,
Win32 device paths, and `GLOBALROOT` paths. Because the meaningful namespace marker contains no
letters, case variants in `UNC`, `GLOBALROOT`, device names, and later components are rejected
without separate parsing. Mixed forward/backslash spellings of the marker are also rejected.

Ordinary fully qualified DOS paths retain D4 validation. Ordinary isolated pairs remain accepted,
neither override preserves production defaults, and all other D4 invalid-pair rules remain in
force. No filesystem probe or device-path translation is introduced.

## Execution boundary

Rejection happens inside `NormalizeOverride` before any path API is called. The existing
`CommandContext` environment-reader and hardware-factory composition seam therefore stops device
paths before config, migration, or hardware construction. `Program` retains its structured JSON
`ConfigError` response with exit code 2.

## Verification

- Table-driven tests include device prefixes over the real AppData path and otherwise-safe
  isolated roots: extended drive, extended UNC, Volume GUID, `\\.\` device, `GLOBALROOT`,
  mixed separators, and case variants.
- A command-level JSON test locks the ordinary file underlying an extended path and records
  hardware-factory calls. The expected namespace error proves config was not opened and hardware
  was not constructed; sentinel bytes remain unchanged.
- Existing default and ordinary isolated-pair cases remain green.
- Full CLI/Core suites and NativeAOT publish run after focused GREEN.
- Published partial and both-set ordinary-path proofs are repeated, and one published device pair
  must return exit 2 without changing its underlying sentinel files.
