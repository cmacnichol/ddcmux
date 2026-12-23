# D4 command-path override safety design

> **D6 supersession:** This document records the D4 design. The current override contract accepts
> only local DOS-drive absolute paths (`ASCII letter + ':' + separator`) and rejects every UNC,
> object-manager, and device path before any `Path` API. No-override production defaults remain
> unchanged.

## Purpose

The NativeAOT verification seam must never combine an isolated fixture with a live production
config path. `CMM_CONFIG_PATH` and `CMM_LEGACY_CONFIG_PATH` therefore form one atomic override
pair, validated before any config, legacy, or hardware access.

## Resolution contract

`CommandPaths.Resolve` has two modes:

1. When neither variable is defined, return `ConfigStore.DefaultPath` and
   `ConfigStore.LegacyPath` unchanged.
2. When override mode is requested, both variables must be defined and non-blank.

An override pair is accepted only when:

- both values are fully qualified paths;
- both canonical paths are distinct using Windows case-insensitive comparison;
- neither path is inside the real Application Data directory;
- the paths share a common ancestor below the volume root.

Defined blank values, partial pairs, relative paths, identical paths, Application Data paths, and
pairs whose only common ancestor is the volume root throw `ConfigException`. Validation performs
string/path normalization only and must not probe the filesystem.

## Execution boundary

The environment pair is resolved before `Win32MonitorHardware` is constructed and before
`ConfigStore` or `ConfigMigration` is called. `Program` retains its existing `ConfigException`
boundary, so human mode receives a config diagnostic and JSON mode receives one structured error
document with exit code 2.

## Verification

- Table-driven unit coverage proves every invalid pair is rejected.
- Default-path and valid-isolated-pair tests preserve existing behavior.
- A command-level JSON test uses sentinel files and hardware that fails if touched, proving partial
  overrides stop before config or hardware access.
- NativeAOT runtime proof runs the published executable twice:
  - one partial override must exit 2 without creating or changing isolated files;
  - the valid both-set pair must migrate and save only inside the isolated common root.
