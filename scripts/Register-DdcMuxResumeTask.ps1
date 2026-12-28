<#
.SYNOPSIS
Registers a scheduled task that reconciles monitor inputs after the machine wakes or is unlocked.

.DESCRIPTION
Monitors frequently come back on the wrong input after sleep or a power cycle. A one-shot CLI
cannot watch for that, so Windows Task Scheduler provides the trigger instead. This captures most
of the value a resident daemon would add, with nothing running in the background.

.EXAMPLE
.\Register-DdcMuxResumeTask.ps1 -DdcMuxPath "$env:LOCALAPPDATA\Programs\ddcmux\ddcmux.exe"
#>
param(
    [Parameter(Mandatory)] [string]$DdcMuxPath,
    [string]$TaskName = 'ddcmux reconcile on resume'
)

if (-not (Test-Path $DdcMuxPath)) { throw "ddcmux.exe not found at '$DdcMuxPath'." }

$wakeSubscription = @'
<QueryList>
  <Query Id="0" Path="System">
    <Select Path="System">*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]</Select>
  </Query>
</QueryList>
'@

$userSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$escapedUserSid = [System.Security.SecurityElement]::Escape($userSid)
$escapedDdcMuxPath = [System.Security.SecurityElement]::Escape(
    (Resolve-Path -LiteralPath $DdcMuxPath).Path)
$escapedWakeSubscription = [System.Security.SecurityElement]::Escape($wakeSubscription)

# New-ScheduledTaskTrigger cannot express event or session-unlock triggers, so register the two
# native Task Scheduler schema elements directly.
$taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Reconcile monitor inputs after resume or workstation unlock.</Description>
  </RegistrationInfo>
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$escapedWakeSubscription</Subscription>
    </EventTrigger>
    <SessionStateChangeTrigger>
      <Enabled>true</Enabled>
      <UserId>$escapedUserSid</UserId>
      <StateChange>SessionUnlock</StateChange>
    </SessionStateChangeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>$escapedUserSid</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>$escapedDdcMuxPath</Command>
      <Arguments>reconcile</Arguments>
    </Exec>
  </Actions>
</Task>
"@

Register-ScheduledTask -TaskName $TaskName -Xml $taskXml `
    -Force -ErrorAction Stop | Out-Null

Write-Output "Registered '$TaskName'. Remove it with: Unregister-ScheduledTask -TaskName '$TaskName'"
Write-Output "A monitor that was powered off during a switch will now be corrected on resume."
