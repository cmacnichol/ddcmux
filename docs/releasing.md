# Releasing

Stable releases use matching three-part project versions and Git tags. For the first release,
`src/DdcMux.Cli/DdcMux.Cli.csproj` contains `<Version>1.0.0</Version>` and the matching tag is `v1.0.0`. For
each later release, update that one `Version` element first.

After the release commit is merged, open **Actions → Release ddcmux → Run workflow** on GitHub with the
`main` branch selected, or run:

```powershell
gh workflow run release.yml --ref main
```

This releases the current `main` commit and creates the matching tag. It stops before building if that
version was already released. Pushing the tag yourself starts the same workflow:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The workflow runs the tests and the NativeAOT publish, checks the version metadata, then creates a
GitHub Release containing `ddcmux.exe` and `THIRD-PARTY-NOTICES.txt`. Tests that need a physical monitor
are skipped. Confirm that the workflow passed and both files are attached before announcing the release.

When you add a package or move to a new .NET version, update `THIRD-PARTY-NOTICES.txt`. Check for code that a
package bundles from other projects, because its own license file may not mention it.

`release/ddcmux.exe` is a build output and is not tracked in Git. A locally built executable contains your
local build path, so distribute only the one built by the workflow.
