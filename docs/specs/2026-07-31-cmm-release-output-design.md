# cmm icon asset and release-output design

## Goal

Keep the executable icon with its owning CLI project and make every NativeAOT publish leave a
single runnable release artifact at the repository root.

## Asset ownership

`cmm.ico` will move from the repository root to `src/Cmm.Cli/Assets/cmm.ico`. The CLI project will
set `ApplicationIcon` to this project-local path, so the icon remains a versioned source asset and
is embedded by the standard Windows compiler and NativeAOT publish pipeline.

## Release artifact

An MSBuild target that runs after `Publish` will create `release/` at the repository root and copy
only `$(PublishDir)cmm.exe` to `release/cmm.exe`. The normal publish directory remains unchanged;
the root release directory is an ignored convenience output rather than a second publish layout.

## Verification

A build-contract test will assert the icon location, application-icon value, and publish-copy
target. A fresh Release NativeAOT publish will verify both the standard publish executable and the
root `release/cmm.exe` copy.
