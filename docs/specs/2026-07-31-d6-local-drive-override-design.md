# D6 local-drive-only override design

## Purpose

D5 rejects Win32 `\\?\` and `\\.\` prefixes, but Windows and .NET also accept NT object-manager
aliases such as `\??\C:\...`. `Path.IsPathFullyQualified` returns true, `Path.GetFullPath`
preserves the alias, and filesystem operations can resolve it. A paired alias of the real
Application Data directory therefore bypasses lexical containment.

Lexical validation also cannot prove that an ordinary UNC path is isolated:
`\\localhost\C$\Users\...\AppData` and other server/share aliases can name the live local tree.
The runtime override seam exists only for isolated local fixtures, so override mode will accept
local DOS-drive absolute paths only.

## Resolution contract

When neither environment override is defined, `CommandPaths.Resolve` returns
`ConfigStore.DefaultPath` and `ConfigStore.LegacyPath` unchanged. Defaults do not pass through the
override grammar.

Every non-blank override is inspected before any `Path` API. It is eligible only when:

- character 0 is an ASCII letter `A`-`Z` or `a`-`z`;
- character 1 is `:`;
- character 2 is either `\` or `/`.

The existing D5 device-prefix diagnostic remains for `\\?\` and `\\.\`. Every other spelling,
including `\??\` with mixed slashes, NT `UNC`, Volume GUID, and `GLOBALROOT` forms, root-relative
paths, drive-relative paths, and all UNC paths, throws `ConfigException` stating that runtime
overrides must use a local drive absolute path.

After the lexical allowlist succeeds, existing D4 normalization, distinct-file, Application Data,
and common-ancestor rules continue unchanged.

## Execution boundary

The allowlist is pure character inspection in `CommandPaths.NormalizeOverride` and runs before
`Path.IsPathFullyQualified` and `Path.GetFullPath`. Existing `CommandContext` composition therefore
rejects invalid aliases before config, migration, filesystem, or hardware access. `Program`
continues to emit structured JSON exit code 2.

## Verification

- Table-driven RED covers `\??\` drive/AppData aliases, slash variants, and case variants in its
  `UNC`, Volume GUID, and `GLOBALROOT` suffixes.
- Ordinary UNC and forward-slash UNC pairs are rejected.
- Existing real isolated local pairs, a lowercase/mixed-separator local pair, and production
  defaults remain accepted.
- A command JSON test locks the ordinary file underlying a `\??\` alias and records hardware
  construction; the local-drive policy error and unchanged sentinels prove no access.
- Full CLI/Core suites, NativeAOT publish, and published partial, valid local-pair, and locked NT
  alias proofs run before commit. A locked `\\localhost\C$` alias proves UNC rejection before
  network or config access.
