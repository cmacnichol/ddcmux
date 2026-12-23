param(
    [string]$RepositoryRoot = (Split-Path $PSScriptRoot -Parent)
)

$ErrorActionPreference = 'Stop'

function Assert-Launcher {
    param(
        [Parameter(Mandatory)] [bool]$Condition,
        [Parameter(Mandatory)] [string]$Message
    )

    if (-not $Condition) { throw $Message }
}

$scriptPath = Join-Path $RepositoryRoot 'scripts\New-DdcMuxProfileLauncher.ps1'
$publishedDdcMux = Join-Path $RepositoryRoot 'release\ddcmux.exe'

if (-not (Test-Path -LiteralPath $publishedDdcMux)) {
    throw "Publish ddcmux.exe before running this contract test: '$publishedDdcMux'."
}

# A path with spaces and percent signs: quoting and cmd.exe expansion are the failure modes this
# test exists to catch.
$root = Join-Path ([IO.Path]::GetTempPath()) ("ddcmux launcher tests " + [guid]::NewGuid())
$exeDir = Join-Path $root 'program%files'
$outputDir = Join-Path $root 'stream deck buttons'
New-Item -ItemType Directory -Path $exeDir -Force | Out-Null
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$exePath = Join-Path $exeDir 'ddcmux.exe'
Copy-Item -LiteralPath $publishedDdcMux -Destination $exePath

try {
    # --- 1. Generation shape -------------------------------------------------
    $generated = & $scriptPath -DdcMuxPath $exePath -ProfileName 'Work', 'Home' -OutputPath $outputDir

    Assert-Launcher ($generated.Count -eq 2) 'One launcher per named profile is required.'

    $workLauncher = Join-Path $outputDir 'ddcmux-Work.cmd'
    Assert-Launcher (Test-Path -LiteralPath $workLauncher) "Expected '$workLauncher'."

    $body = Get-Content -LiteralPath $workLauncher -Raw
    Assert-Launcher (
        $body -match [regex]::Escape("`"$($exePath -replace '%', '%%')`" profile `"Work`"")
    ) 'The launcher must quote the resolved ddcmux.exe path and escape percent signs for cmd.exe.'
    Assert-Launcher (
        $body -match [regex]::Escape('exit /b %ERRORLEVEL%')
    ) 'The launcher must propagate the native exit code.'
    Assert-Launcher (
        $body -notmatch '--verify'
    ) 'Verification must not be requested unless -Verify was passed.'
    Assert-Launcher (
        $body -notmatch '(?i)Import-Module|ControlMyMonitor|dxva2|powershell|pwsh'
    ) 'A launcher must contain nothing but a call to ddcmux.exe.'

    $verified = & $scriptPath -DdcMuxPath $exePath -ProfileName 'Work' -OutputPath $outputDir -Verify
    Assert-Launcher (
        (Get-Content -LiteralPath $verified[0].FullName -Raw) -match [regex]::Escape('profile "Work" --verify')
    ) '-Verify must append the native --verify switch.'

    'New-DdcMuxProfileLauncher generation contract GREEN'

    # --- 2. Unsafe profile names are refused, not mangled --------------------
    foreach ($unsafe in @('He said "hi"', 'Work%PATH%', 'a\b')) {
        $rejected = $false
        try { & $scriptPath -DdcMuxPath $exePath -ProfileName $unsafe -OutputPath $outputDir }
        catch { $rejected = $true }
        Assert-Launcher $rejected "Profile name '$unsafe' must be refused, not quoted into a batch file."
    }

    'New-DdcMuxProfileLauncher name validation contract GREEN'

    # --- 3. Values written to an OEM batch file must round-trip -------------
    $unicodeOutputDir = Join-Path $root 'unicode rejection'
    $unicodeNameError = $null
    try {
        & $scriptPath -DdcMuxPath $exePath -ProfileName 'Work🚀' -OutputPath $unicodeOutputDir | Out-Null
    }
    catch {
        $unicodeNameError = $_.Exception.Message
    }
    Assert-Launcher (
        $unicodeNameError -match 'OEM code page'
    ) 'A profile name that cannot round-trip through the OEM code page must be rejected.'

    $unicodeExeDir = Join-Path $root 'program🚀files'
    New-Item -ItemType Directory -Path $unicodeExeDir -Force | Out-Null
    $unicodeExePath = Join-Path $unicodeExeDir 'ddcmux.exe'
    Copy-Item -LiteralPath $publishedDdcMux -Destination $unicodeExePath

    $unicodePathError = $null
    try {
        & $scriptPath -DdcMuxPath $unicodeExePath -ProfileName 'Work' -OutputPath $unicodeOutputDir | Out-Null
    }
    catch {
        $unicodePathError = $_.Exception.Message
    }
    Assert-Launcher (
        $unicodePathError -match 'OEM code page'
    ) 'A ddcmux.exe path that cannot round-trip through the OEM code page must be rejected.'

    'New-DdcMuxProfileLauncher OEM round-trip contract GREEN'

    # --- 4. Explicit empty names are invalid, not an enumeration request ----
    $emptyStubDir = Join-Path $root 'empty-name-stub'
    $emptyOutputDir = Join-Path $root 'empty-name-output'
    New-Item -ItemType Directory -Path $emptyStubDir -Force | Out-Null
    $emptyStub = Join-Path $emptyStubDir 'ddcmux.cmd'
    Set-Content -LiteralPath $emptyStub -Encoding ascii -Value @(
        '@echo off',
        'echo {"desiredSource":"Home","profiles":[{"name":"Home","cycleOrder":1,"mappedMonitors":2,"desired":true}]}'
    )

    $emptyNameError = $null
    try {
        & $scriptPath -DdcMuxPath $emptyStub -ProfileName '' -OutputPath $emptyOutputDir | Out-Null
    }
    catch {
        $emptyNameError = $_.Exception.Message
    }
    Assert-Launcher (
        $emptyNameError -eq 'A profile name cannot be empty.'
    ) 'An explicitly bound empty -ProfileName must be rejected instead of enumerating profiles.'

    'New-DdcMuxProfileLauncher explicit empty name contract GREEN'

    # --- 5. End to end: a real published ddcmux.exe, and its exit code ---------
    # The native config is redirected so this never reads or writes the user's own profile, and
    # it names no monitors, so ddcmux fails at planning and never writes VCP 60 to real hardware.
    $configDir = Join-Path $root 'native'
    $legacyDir = Join-Path $root 'legacy'
    New-Item -ItemType Directory -Path $configDir -Force | Out-Null
    New-Item -ItemType Directory -Path $legacyDir -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $configDir 'config.json') -Encoding utf8 -Value `
        '{"schemaVersion":3,"sources":["Work"],"monitors":[]}'

    $env:DDCMUX_CONFIG_PATH = Join-Path $configDir 'config.json'
    $env:DDCMUX_LEGACY_CONFIG_PATH = Join-Path $legacyDir 'config.json'
    try {
        & cmd.exe /c "`"$workLauncher`"" | Out-Null
        Assert-Launcher (
            $LASTEXITCODE -eq 2
        ) "The launcher must propagate ddcmux.exe's exit code; got $LASTEXITCODE, expected 2."
    }
    finally {
        Remove-Item Env:\DDCMUX_CONFIG_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:\DDCMUX_LEGACY_CONFIG_PATH -ErrorAction SilentlyContinue
    }

    'New-DdcMuxProfileLauncher exit code contract GREEN'

    # --- 6. Enumeration comes from ddcmux profiles --json ----------------------
    # Keep this last because it deliberately overwrites ddcmux-Work.cmd with a stub path.
    $stubDir = Join-Path $root 'stub'
    New-Item -ItemType Directory -Path $stubDir -Force | Out-Null
    $stub = Join-Path $stubDir 'ddcmux.cmd'
    Set-Content -LiteralPath $stub -Encoding ascii -Value @(
        '@echo off',
        'echo {"desiredSource":"Home","profiles":[{"name":"Home","cycleOrder":1,"mappedMonitors":2,"desired":true},{"name":"Work","cycleOrder":2,"mappedMonitors":2,"desired":false}]}'
    )

    $enumerated = & $scriptPath -DdcMuxPath $stub -OutputPath $outputDir
    Assert-Launcher (
        ($enumerated.Name | Sort-Object) -join ',' -eq 'ddcmux-Home.cmd,ddcmux-Work.cmd'
    ) 'Omitting -ProfileName must generate a launcher for every configured profile.'

    'New-DdcMuxProfileLauncher enumeration contract GREEN'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
