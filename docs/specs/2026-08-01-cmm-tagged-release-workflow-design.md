# cmm Tagged Release Workflow Design

> **Amended 2026-12-21:** the workflow can also be started on request (`workflow_dispatch`) from
> `main`. It then takes the version from the project file and creates the matching tag after the
> tests, publish, and metadata check pass. The tag-push route below is unchanged.

## Goal

Publish a versioned Windows NativeAOT `cmm.exe` as a GitHub Release asset whenever an exact
three-part version tag is pushed. The first release version is `1.0.0`, represented by tag
`v1.0.0`.

## Release contract

The release commit is the commit referenced by a pushed tag in the form
`v<major>.<minor>.<patch>`. A broad GitHub tag filter starts the workflow, and an explicit
PowerShell validation step rejects every tag that does not match `^v\d+\.\d+\.\d+$`.

`src/Cmm.Cli/Cmm.Cli.csproj` is the source of the product version. It initially declares
`<Version>1.0.0</Version>`. Before creating a later release tag, the release commit must update
that property. The workflow removes the leading `v` from the tag and fails unless the result
exactly equals the project version. A tag therefore cannot publish a binary whose source version
differs from the release name.

## Executable metadata

The CLI project derives all Windows and managed metadata from the three-part `Version` property:

- `AssemblyVersion` is `$(Version).0`.
- `FileVersion` is `$(Version).0`.
- `InformationalVersion` is exactly `$(Version)`.

For `v1.0.0`, the resulting executable reports file and assembly version `1.0.0.0` and product
version `1.0.0`. The informational version does not append a source revision. Future stable
releases update only the three-part `Version` value; the other metadata remains derived.

## Workflow

Create `.github/workflows/release.yml` with the following boundaries:

- Trigger only for pushed tags matching the broad glob `v*.*.*`; strict validation happens in
  the job before restore, test, publish, or release creation.
- Run one job on `windows-latest` with `contents: write` and no broader permissions.
- Use GitHub-owned `actions/checkout@v6` and `actions/setup-dotnet@v6` with .NET SDK `10.0.x`.
- Restore `cmm.sln`, run the complete solution test suite in Release configuration, and publish
  `src/Cmm.Cli/Cmm.Cli.csproj` in Release configuration through its existing `win-x64` NativeAOT
  settings.
- Keep the existing MSBuild `CopyReleaseExecutable` target as the sole producer of
  `release/cmm.exe`.
- Verify that `release/cmm.exe` exists and that its Windows `FileVersion` and `ProductVersion`
  equal the values derived from the validated release version.
- Create a non-draft GitHub Release with generated notes and attach `release/cmm.exe` using the
  GitHub CLI already available on the hosted runner. Pass `--verify-tag` so release creation never
  manufactures a different tag.

The workflow does not commit the generated executable back to `main`. The tag remains immutable,
and the GitHub Release is the durable home of the artifact built from that tag.

## Failure behavior

Every validation, restore, test, publish, metadata, and release command is fail-fast. Release
creation is the last step, so an invalid tag, version mismatch, failing test, failed NativeAOT
publish, missing output, or incorrect EXE metadata leaves no new GitHub Release. The workflow
does not swallow errors or publish an unverified binary.

The first release has no earlier-release requirement. Later release-note generation may compare
with prior releases through GitHub's standard generated-notes behavior. Prerelease tag syntax,
draft releases, code signing, installers, archives, checksums, multi-architecture builds, and
automatic source commits are outside this scope.

## Verification

Extend `tests/Cmm.Cli.Tests/BuildContractTests.cs` before changing production configuration.
Contract tests will assert:

1. The CLI project declares `Version` as `1.0.0` and derives `AssemblyVersion`, `FileVersion`, and
   `InformationalVersion` from it.
2. The release workflow exists and contains the approved tag trigger, strict tag/project-version
   validation, Windows runner, .NET 10 setup, complete test command, NativeAOT publish command,
   EXE metadata verification, least-privilege permission, and `gh release create` asset command.

The implementation follows RED/GREEN: add the contract tests, observe their expected failure,
add the minimal project and workflow configuration, then rerun focused and full tests. Final local
verification also performs a fresh Release NativeAOT publish and reads
`release/cmm.exe` through PowerShell `VersionInfo` to prove file version `1.0.0.0` and product
version `1.0.0`.

The GitHub-hosted release-creation step cannot be executed locally without creating external
repository state. Its local verification is limited to the workflow contract, exact commands,
project/tag comparison logic, tests, publish output, and binary metadata. The first pushed
`v1.0.0` tag will exercise the complete hosted workflow.

## Release procedure

Document this maintainer sequence in `README.md`:

1. Update `<Version>` in `src/Cmm.Cli/Cmm.Cli.csproj` to the next three-part stable version.
2. Commit and merge that release commit.
3. Create the matching tag, such as `git tag v1.0.0`.
4. Push the tag, such as `git push origin v1.0.0`.
5. Confirm the GitHub Release completed and contains the versioned `cmm.exe` asset.
