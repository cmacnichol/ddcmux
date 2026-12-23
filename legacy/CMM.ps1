<#
.SYNOPSIS
CLI entry point for external callers (Stream Deck, macro pads, shortcuts).

.EXAMPLE
pwsh.exe -NoProfile -File CMM.ps1 -ProfileA "Work" -ProfileB "Home"

.EXAMPLE
pwsh.exe -NoProfile -File CMM.ps1 -SetMonitor "Main" -SetInput "HDMI 1"

.NOTES
Replaced by ddcmux.exe. New setups should use "ddcmux profile Work" or "ddcmux toggle Work Home";
legacy/README.md lists the replacement for each option.

Use -ProfileA/-ProfileB to toggle, not "-Toggle A B". Under `pwsh -File`, PowerShell binds
arguments as literal strings, so an array parameter never receives two space-separated tokens:
"-Toggle A B" put only "A" into -Toggle and bound "B" to the first positional parameter (-Apply).
The legacy form is still accepted below for shortcuts generated before this was fixed.
#>
param(
    [Parameter(Mandatory = $false)] [string]$Apply,
    [Parameter(Mandatory = $false)] [string]$ProfileA,
    [Parameter(Mandatory = $false)] [string]$ProfileB,
    [Parameter(Mandatory = $false)] [string[]]$Toggle,
    [Parameter(Mandatory = $false)] [string]$SetMonitor,
    [Parameter(Mandatory = $false)] [string]$SetInput,
    [Parameter(Mandatory = $false)] [switch]$Verify,
    [Parameter(Mandatory = $false)] [switch]$NoVerify,   # Retained for existing shortcuts; now the default.
    [Parameter(Mandatory = $false)] [switch]$Diagnose
)

# Fail loudly into the log rather than silently doing nothing. The previous version set
# SilentlyContinue globally, which hid even the module-load failure.
$ErrorActionPreference = 'Stop'

$errLog = Join-Path $env:APPDATA "ControlMyMonitorWrapper\error.log"

function Write-CMMLog([string]$Message) {
    try {
        $dir = Split-Path $errLog -Parent
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        "$(Get-Date -Format 'u'): $Message" | Out-File $errLog -Append
    } catch { }
}

try {
    $modulePath = Join-Path $PSScriptRoot "ControlMyMonitor\ControlMyMonitor.psd1"
    if (Test-Path $modulePath) {
        Import-Module $modulePath -Force -ErrorAction Stop
    } elseif (Get-Module -ListAvailable ControlMyMonitor) {
        Import-Module ControlMyMonitor -Force -ErrorAction Stop
    } else {
        throw "Cannot find the ControlMyMonitor module at '$modulePath' or in the module path."
    }
} catch {
    Write-CMMLog "Module load failed: $_"
    throw
}

# Normalise the toggle arguments into exactly two profile names, accepting every form that
# shortcuts in the wild might use.
$togglePair = $null
if ($ProfileA -and $ProfileB) {
    $togglePair = @($ProfileA, $ProfileB)
}
elseif ($Toggle) {
    # "-Toggle A,B" arrives as one literal string under -File, so split on commas too.
    $parts = @($Toggle | ForEach-Object { $_ -split ',' } | Where-Object { $_ -and $_.Trim() } | ForEach-Object { $_.Trim().Trim('"') })
    if ($parts.Count -ge 2) {
        $togglePair = @($parts[0], $parts[1])
    }
    elseif ($parts.Count -eq 1 -and $Apply) {
        # Legacy "-Toggle A B": "B" landed on -Apply. Nobody combines -Apply with -Toggle
        # deliberately, so treat it as the toggle it was meant to be.
        Write-CMMLog "Legacy '-Toggle A B' form detected; treating as -ProfileA '$($parts[0])' -ProfileB '$Apply'. Regenerate this shortcut with New-CMMShortcut."
        $togglePair = @($parts[0], $Apply)
        $Apply = $null
    }
}

try {
    if ($Diagnose) {
        Get-CMMMonitors | Format-Table Alias, Model, EdidSerial, Uid, GdiName, Primary -AutoSize
        Test-CMMConfig  | Format-Table -AutoSize
    }
    elseif ($togglePair) {
        Invoke-CMMProfileToggle -ProfileA $togglePair[0] -ProfileB $togglePair[1]
    }
    elseif ($Toggle -or $ProfileA -or $ProfileB) {
        throw "Toggling needs two profile names: use -ProfileA 'X' -ProfileB 'Y'."
    }
    elseif ($Apply) {
        Invoke-CMMProfile -Name $Apply -Verify:$Verify
    }
    elseif ($SetMonitor -and $SetInput) {
        Set-CMMInputSelect -MonitorName $SetMonitor -InputName $SetInput
    }
    elseif ($SetMonitor -or $SetInput) {
        throw "-SetMonitor and -SetInput must be supplied together."
    }
    else {
        Write-Output "Usage: pwsh.exe -NoProfile -File CMM.ps1 -Apply 'ProfileName' [-Verify]"
        Write-Output "       pwsh.exe -NoProfile -File CMM.ps1 -ProfileA 'Work' -ProfileB 'Home'"
        Write-Output "       pwsh.exe -NoProfile -File CMM.ps1 -SetMonitor 'MonitorName' -SetInput 'InputName'"
        Write-Output "       pwsh.exe -NoProfile -File CMM.ps1 -Diagnose"
    }
} catch {
    Write-CMMLog "$_"
    throw
}
