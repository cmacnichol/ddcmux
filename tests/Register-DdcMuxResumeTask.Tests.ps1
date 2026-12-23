param(
    [string]$RepositoryRoot = (Split-Path $PSScriptRoot -Parent)
)

$ErrorActionPreference = 'Stop'

function Assert-Task19 {
    param(
        [Parameter(Mandatory)] [bool]$Condition,
        [Parameter(Mandatory)] [string]$Message
    )

    if (-not $Condition) { throw $Message }
}

$scriptPath = Join-Path $RepositoryRoot 'scripts\Register-DdcMuxResumeTask.ps1'
$ddcmuxPath = Join-Path $RepositoryRoot 'src\DdcMux.Cli\bin\Release\net10.0\win-x64\publish\ddcmux.exe'

if (-not (Test-Path $ddcmuxPath)) {
    throw "Publish ddcmux.exe before running this contract test: '$ddcmuxPath'."
}

$global:task19Registration = $null

function global:New-ScheduledTaskAction {
    throw 'The resume task must use native Task Scheduler XML triggers.'
}

function global:New-CimInstance {
    throw 'The resume task must use native Task Scheduler XML triggers.'
}

function global:New-ScheduledTaskSettingsSet {
    throw 'The resume task must use native Task Scheduler XML triggers.'
}

function global:Register-ScheduledTask {
    [CmdletBinding()]
    param($TaskName, $Xml, [switch]$Force)

    $global:task19Registration = [pscustomobject]@{
        TaskName = $TaskName
        Xml = $Xml
        Force = [bool]$Force
        ErrorAction = $PSBoundParameters.ErrorAction
    }
}

try {
    $output = & $scriptPath -DdcMuxPath $ddcmuxPath

    Assert-Task19 (
        $global:task19Registration.TaskName -eq 'ddcmux reconcile on resume'
    ) 'Registration used the wrong task name.'
    Assert-Task19 $global:task19Registration.Force 'Registration must replace an existing task.'
    Assert-Task19 (
        $global:task19Registration.ErrorAction -eq
            [System.Management.Automation.ActionPreference]::Stop
    ) 'Register-ScheduledTask must use -ErrorAction Stop.'

    [xml]$taskXml = $global:task19Registration.Xml
    $wake = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Triggers']/*[local-name()='EventTrigger']")
    Assert-Task19 ($null -ne $wake) 'Expected a Task Scheduler event trigger for wake.'
    Assert-Task19 (
        $wake.Subscription -match 'Microsoft-Windows-Power-Troubleshooter' -and
        $wake.Subscription -match 'EventID=1'
    ) 'Wake trigger must subscribe to Power-Troubleshooter Event ID 1.'

    $unlock = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Triggers']/*[local-name()='SessionStateChangeTrigger']")
    Assert-Task19 ($null -ne $unlock) 'Expected a Task Scheduler session-state trigger.'
    Assert-Task19 (
        $unlock.StateChange -eq 'SessionUnlock'
    ) 'Session-state trigger must run on workstation unlock.'

    $command = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Actions']/*[local-name()='Exec']/*[local-name()='Command']")
    $arguments = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Actions']/*[local-name()='Exec']/*[local-name()='Arguments']")
    Assert-Task19 (
        $command.InnerText -eq $ddcmuxPath
    ) 'Scheduled action must execute the requested ddcmux.exe.'
    Assert-Task19 (
        $arguments.InnerText -eq 'reconcile'
    ) 'Scheduled action must pass reconcile.'

    $principal = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Principals']/*[local-name()='Principal']")
    Assert-Task19 (
        -not [string]::IsNullOrWhiteSpace($principal.UserId)
    ) 'Task principal must name the registering Windows user.'
    Assert-Task19 (
        $principal.LogonType -eq 'InteractiveToken'
    ) 'Task must use the current interactive user token.'

    $settings = $taskXml.SelectSingleNode(
        "/*[local-name()='Task']/*[local-name()='Settings']")
    Assert-Task19 (
        $settings.StartWhenAvailable -eq 'true'
    ) 'Task must start when a missed trigger becomes available.'
    Assert-Task19 (
        $settings.ExecutionTimeLimit -eq 'PT2M'
    ) 'Task execution must be limited to two minutes.'
    Assert-Task19 (
        $settings.IdleSettings.StopOnIdleEnd -eq 'false'
    ) 'Task must not stop when idle ends.'

    Assert-Task19 (
        ($output -join "`n") -match "Registered 'ddcmux reconcile on resume'"
    ) 'Successful registration must print removal guidance.'

    'Register-DdcMuxResumeTask XML trigger contract GREEN'
}
finally {
    Remove-Item Function:\New-ScheduledTaskAction -ErrorAction SilentlyContinue
    Remove-Item Function:\New-CimInstance -ErrorAction SilentlyContinue
    Remove-Item Function:\New-ScheduledTaskSettingsSet -ErrorAction SilentlyContinue
    Remove-Item Function:\Register-ScheduledTask -ErrorAction SilentlyContinue
    Remove-Variable task19Registration -Scope Global -ErrorAction SilentlyContinue
}

$global:task19FailureErrorAction = $null

function global:Register-ScheduledTask {
    [CmdletBinding()]
    param($TaskName, $Xml, [switch]$Force)

    $global:task19FailureErrorAction = $PSBoundParameters.ErrorAction
    if ($PSBoundParameters.ErrorAction -eq [System.Management.Automation.ActionPreference]::Stop) {
        throw 'Access is denied.'
    }

    Write-Error 'Access is denied.' -ErrorAction Continue
}

try {
    $failureOutput = @()
    $failure = $null
    try {
        $failureOutput = & $scriptPath -DdcMuxPath $ddcmuxPath 2>&1
    }
    catch {
        $failure = $_
    }

    Assert-Task19 ($null -ne $failure) 'Registration failure must terminate the script.'
    Assert-Task19 (
        $global:task19FailureErrorAction -eq
            [System.Management.Automation.ActionPreference]::Stop
    ) 'Register-ScheduledTask must use -ErrorAction Stop.'
    Assert-Task19 (
        ($failureOutput -join "`n") -notmatch "^Registered '"
    ) 'Registration failure must not print success guidance.'

    'Register-DdcMuxResumeTask failure contract GREEN'
}
finally {
    Remove-Item Function:\Register-ScheduledTask -ErrorAction SilentlyContinue
    Remove-Variable task19FailureErrorAction -Scope Global -ErrorAction SilentlyContinue
}
