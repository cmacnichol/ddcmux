# cmm executable icon design

## Goal

Embed the repository's `cmm.ico` in the Windows `cmm.exe` produced by both normal builds and the
NativeAOT publish path.

## Design

`src/Cmm.Cli/Cmm.Cli.csproj` will declare MSBuild's `ApplicationIcon` property with a repository-
relative path to `cmm.ico`. This keeps the icon as a versioned source asset and lets the standard
Windows compiler and NativeAOT publish pipeline embed it without a custom post-processing step.

## Verification

An automated project-file contract test will assert the property and asset path. A fresh
`dotnet publish src/Cmm.Cli/Cmm.Cli.csproj -c Release` will confirm that the current NativeAOT
pipeline succeeds with the icon configuration.
