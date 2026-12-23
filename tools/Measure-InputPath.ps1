<#
.SYNOPSIS
Measures the warm input-command latency of two explicit published ddcmux.exe binaries.

.DESCRIPTION
Runs each executable once to warm it, then records at least ten timed samples per executable using
Stopwatch. The CSV retains the executable hash, exact argument array, rig identifier, stdout,
stderr, and exit code for every warmup and sample. It does not discover binaries, configuration,
or monitors, and it never invokes ddcmux unless the caller supplies its path and arguments.

.EXAMPLE
.\tools\Measure-InputPath.ps1 `
  -BeforeExecutable C:\evidence\pre-foundation\ddcmux.exe `
  -AfterExecutable C:\evidence\phase2\ddcmux.exe `
  -CommandArguments @('switch', 'Work', '--no-verify') `
  -Scenario 'switch --no-verify' `
  -RigIdentifier 'desk-2026-08-01' `
  -OutputCsv C:\evidence\switch-no-verify.csv

.EXAMPLE
.\tools\Measure-InputPath.ps1 `
  -BeforeExecutable C:\evidence\pre-foundation\ddcmux.exe `
  -AfterExecutable C:\evidence\phase2\ddcmux.exe `
  -Scenario 'bare cycle' `
  -RigIdentifier 'desk-2026-08-01' `
  -OutputCsv C:\evidence\bare-cycle.csv
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$BeforeExecutable,

    [Parameter(Mandatory)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string]$AfterExecutable,

    # An omitted value is the explicit bare-cycle argument list.
    [AllowEmptyCollection()]
    [string[]]$CommandArguments = @(),

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Scenario,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$RigIdentifier,

    [Parameter(Mandatory)]
    [string]$OutputCsv,

    [ValidateRange(10, [int]::MaxValue)]
    [int]$Iterations = 10
)

$ErrorActionPreference = 'Stop'

function Invoke-TimedExecutable {
    param(
        [Parameter(Mandatory)] [string]$Executable,
        [AllowEmptyCollection()] [string[]]$Arguments = @()
    )

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $Executable
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in $Arguments) {
        [void]$startInfo.ArgumentList.Add($argument)
    }

    $process = [System.Diagnostics.Process]::new()
    try {
        $process.StartInfo = $startInfo
        $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
        if (-not $process.Start()) {
            $stopwatch.Stop()
            throw "Failed to start '$Executable'."
        }

        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $stopwatch.Stop()

        [pscustomobject]@{
            ElapsedMilliseconds = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 3)
            ExitCode = $process.ExitCode
            Stdout = $stdoutTask.GetAwaiter().GetResult()
            Stderr = $stderrTask.GetAwaiter().GetResult()
        }
    }
    finally {
        $process.Dispose()
    }
}

function Get-MedianMilliseconds {
    param([Parameter(Mandatory)] [double[]]$Values)

    $ordered = @($Values | Sort-Object)
    $middle = [int]($ordered.Count / 2)
    if ($ordered.Count % 2 -eq 1) {
        return $ordered[$middle]
    }

    return [Math]::Round(($ordered[$middle - 1] + $ordered[$middle]) / 2, 3)
}

function New-MeasurementRow {
    param(
        [Parameter(Mandatory)] [string]$Role,
        [Parameter(Mandatory)] [string]$ExecutablePath,
        [Parameter(Mandatory)] [string]$ExecutableHash,
        [Parameter(Mandatory)] [string]$RunKind,
        [Parameter(Mandatory)] [int]$Iteration,
        [Parameter(Mandatory)] $Result
    )

    [pscustomobject]@{
        RunId = $runId
        RecordedAtUtc = [DateTime]::UtcNow.ToString('O')
        Scenario = $Scenario
        RigIdentifier = $RigIdentifier
        ExecutableRole = $Role
        ExecutablePath = $ExecutablePath
        ExecutableSha256 = $ExecutableHash
        CommandArguments = ConvertTo-Json -InputObject ([string[]]$CommandArguments) -Compress
        RunKind = $RunKind
        Iteration = $Iteration
        ElapsedMilliseconds = $Result.ElapsedMilliseconds
        ExitCode = $Result.ExitCode
        Stdout = $Result.Stdout
        Stderr = $Result.Stderr
    }
}

$beforePath = (Resolve-Path -LiteralPath $BeforeExecutable).Path
$afterPath = (Resolve-Path -LiteralPath $AfterExecutable).Path
$beforeHash = (Get-FileHash -LiteralPath $beforePath -Algorithm SHA256).Hash
$afterHash = (Get-FileHash -LiteralPath $afterPath -Algorithm SHA256).Hash
$runId = [Guid]::NewGuid().ToString('N')
$rows = [System.Collections.Generic.List[object]]::new()

$executables = @(
    [pscustomobject]@{ Role = 'before'; Path = $beforePath; Hash = $beforeHash },
    [pscustomobject]@{ Role = 'after'; Path = $afterPath; Hash = $afterHash }
)

foreach ($executable in $executables) {
    $warmup = Invoke-TimedExecutable -Executable $executable.Path -Arguments $CommandArguments
    $rows.Add((New-MeasurementRow -Role $executable.Role -ExecutablePath $executable.Path `
        -ExecutableHash $executable.Hash -RunKind 'warmup' -Iteration 0 -Result $warmup))
}

for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
    foreach ($executable in $executables) {
        $sample = Invoke-TimedExecutable -Executable $executable.Path -Arguments $CommandArguments
        $rows.Add((New-MeasurementRow -Role $executable.Role -ExecutablePath $executable.Path `
            -ExecutableHash $executable.Hash -RunKind 'sample' -Iteration $iteration -Result $sample))
    }
}

$csvPath = [IO.Path]::GetFullPath($OutputCsv)
$summaryPath = "$csvPath.$runId.summary.json"
$csvDirectory = Split-Path -Parent $csvPath
if (-not (Test-Path -LiteralPath $csvDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $csvDirectory -Force | Out-Null
}

if (Test-Path -LiteralPath $csvPath) {
    $rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Append
}
else {
    $rows | Export-Csv -LiteralPath $csvPath -NoTypeInformation
}

$beforeSamples = @($rows | Where-Object { $_.ExecutableRole -eq 'before' -and $_.RunKind -eq 'sample' })
$afterSamples = @($rows | Where-Object { $_.ExecutableRole -eq 'after' -and $_.RunKind -eq 'sample' })
$beforeMedian = Get-MedianMilliseconds -Values @($beforeSamples.ElapsedMilliseconds)
$afterMedian = Get-MedianMilliseconds -Values @($afterSamples.ElapsedMilliseconds)
$regressionPercent = if ($beforeMedian -eq 0) { $null } else {
    [Math]::Round((($afterMedian - $beforeMedian) / $beforeMedian) * 100, 3)
}
$allSamplesSucceeded = @($beforeSamples + $afterSamples | Where-Object ExitCode -ne 0).Count -eq 0
$withinTenPercent = $allSamplesSucceeded -and $null -ne $regressionPercent -and $regressionPercent -le 10

$summary = [pscustomobject]@{
    RunId = $runId
    Scenario = $Scenario
    RigIdentifier = $RigIdentifier
    CsvPath = $csvPath
    SummaryJsonPath = $summaryPath
    BeforeExecutableSha256 = $beforeHash
    AfterExecutableSha256 = $afterHash
    BeforeMedianMilliseconds = $beforeMedian
    AfterMedianMilliseconds = $afterMedian
    RegressionPercent = $regressionPercent
    AllSamplesSucceeded = $allSamplesSucceeded
    WithinTenPercentGate = $withinTenPercent
    Note = 'This result is a timing record only. It is not real-hardware verification unless the caller used matching binaries on the approved rig and records that evidence separately.'
}

[IO.File]::WriteAllText(
    $summaryPath,
    (ConvertTo-Json -InputObject $summary -Depth 4) + [Environment]::NewLine,
    [System.Text.UTF8Encoding]::new($false))

$summary
