<#
.SYNOPSIS
Native DDC/CI monitor control for Windows: input switching, VCP get/set, profiles and Stream Deck macros.

.DESCRIPTION
Monitors are addressed by EDID serial, which is burned into the panel, rather than by
\\.\DISPLAYn, which is a renumbering ordinal that changes whenever the display topology changes.
All hardware access goes through dxva2.dll directly -- no external executable, no temp files.
#>

$script:CMMAppData       = Join-Path $env:APPDATA "ControlMyMonitorWrapper"
$script:CMMConfigPath    = Join-Path $script:CMMAppData "config.json"
$script:CMMShortcutsPath = Join-Path $script:CMMAppData "Shortcuts"
$script:CMMErrorLog      = Join-Path $script:CMMAppData "error.log"
$script:CMMNativeDll     = Join-Path $script:CMMAppData "CmmNative.dll"
$script:CMMSchemaVersion = 2

# In-process caches. These live for the lifetime of the session only; a Stream Deck press is a
# fresh process, so nothing here can go stale across invocations.
$script:CMMConfigCache   = $null
$script:CMMHardwareCache = $null

# ---------------------------------------------------------------------------
# Native Layer
# ---------------------------------------------------------------------------

function Initialize-CMMNative {
    <#
    Loads the Cmm.Native interop type. Compiling from source costs ~290ms, which is most of a
    Stream Deck button press, so the assembly is compiled once into AppData and loaded from
    there (~30ms) on every subsequent run. The DLL is rebuilt whenever CmmNative.cs is newer.
    #>
    if ('Cmm.Native' -as [type]) { return }

    $srcPath = Join-Path $PSScriptRoot "CmmNative.cs"
    if (-not (Test-Path $srcPath)) {
        throw "Native source 'CmmNative.cs' not found alongside the module at '$PSScriptRoot'."
    }

    if (-not (Test-Path $script:CMMAppData)) {
        New-Item -ItemType Directory -Path $script:CMMAppData -Force | Out-Null
    }

    $needsBuild = $true
    if (Test-Path $script:CMMNativeDll) {
        $dllTime = (Get-Item $script:CMMNativeDll).LastWriteTimeUtc
        $srcTime = (Get-Item $srcPath).LastWriteTimeUtc
        if ($dllTime -ge $srcTime) { $needsBuild = $false }
    }

    if (-not $needsBuild) {
        try {
            Add-Type -Path $script:CMMNativeDll -ErrorAction Stop
            return
        } catch {
            Write-Verbose "Cached native assembly failed to load, rebuilding: $_"
            $needsBuild = $true
        }
    }

    $source = Get-Content -Path $srcPath -Raw
    try {
        Add-Type -TypeDefinition $source -OutputAssembly $script:CMMNativeDll -OutputType Library -ErrorAction Stop
        Add-Type -Path $script:CMMNativeDll -ErrorAction Stop
    } catch {
        # Cache write can fail on a locked or read-only AppData; fall back to in-memory compile.
        Write-Verbose "Could not cache native assembly ($_). Compiling in-memory."
        Add-Type -TypeDefinition $source -ErrorAction Stop
    }
}

function ConvertTo-CMMVCPByte {
    <#
    Internal. VCP codes are hexadecimal by MCCS convention -- '60' is input select (0x60 = 96),
    '10' is brightness (0x10 = 16), 'D6' is power mode. Values, by contrast, are decimal.
    #>
    param([Parameter(Mandatory)] [string]$VCPCode)

    $clean = $VCPCode.Trim().TrimStart('0')
    if ([string]::IsNullOrWhiteSpace($clean)) { $clean = '0' }
    $parsed = 0
    if (-not [int]::TryParse($clean, [System.Globalization.NumberStyles]::HexNumber,
                             [System.Globalization.CultureInfo]::InvariantCulture, [ref]$parsed)) {
        throw "VCP code '$VCPCode' is not valid hexadecimal (expected e.g. '60', '10', 'D6')."
    }
    if ($parsed -lt 0 -or $parsed -gt 255) {
        throw "VCP code '$VCPCode' is out of range (must be 00-FF)."
    }
    return [byte]$parsed
}

function Format-CMMVCPCode {
    param([byte]$Code)
    return $Code.ToString('X2')
}

# ---------------------------------------------------------------------------
# Hardware Identity
# ---------------------------------------------------------------------------

function Get-CMMMonitorHardware {
    <#
    .SYNOPSIS
    Returns every active monitor with its stable EDID serial and its current GDI device name.

    .DESCRIPTION
    Joins the CCD display-path data (which gives the live \\.\DISPLAYn name and the port UID) to
    the EDID data from WMI (which gives the panel's serial number and model). The EdidSerial is
    the value to persist; GdiName is resolved fresh on every call and must never be stored.

    .EXAMPLE
    Get-CMMMonitorHardware | Format-Table Alias, Model, EdidSerial, GdiName, Bounds
    #>
    [CmdletBinding()]
    param([switch]$Refresh)

    if (-not $Refresh -and $null -ne $script:CMMHardwareCache) { return $script:CMMHardwareCache }

    Initialize-CMMNative

    $paths = [Cmm.Native]::EnumeratePaths()
    if (-not $paths -or $paths.Count -eq 0) {
        Write-Warning "No active display paths found."
        return @()
    }

    # UID -> EDID identity. WMI only reports active monitors, which is exactly our scope.
    $edid = @{}
    try {
        foreach ($m in Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorID -ErrorAction Stop) {
            if ($m.InstanceName -match 'UID(\d+)') {
                $uid = [uint32]$Matches[1]
                $edid[$uid] = [PSCustomObject]@{
                    Model        = (-join ($m.UserFriendlyName | Where-Object { $_ -gt 0 } | ForEach-Object { [char]$_ })).Trim()
                    Manufacturer = (-join ($m.ManufacturerName | Where-Object { $_ -gt 0 } | ForEach-Object { [char]$_ })).Trim()
                    Serial       = (-join ($m.SerialNumberID   | Where-Object { $_ -gt 0 } | ForEach-Object { [char]$_ })).Trim()
                }
            }
        }
    } catch {
        Write-Warning "Could not query monitor EDID data via WMI: $_. Falling back to port UID identity."
    }

    # Desktop geometry, useful for positional aliases like 'TopLeft'. Taken from GetMonitorInfo
    # rather than System.Windows.Forms.Screen -- loading WinForms costs ~300ms and this runs on
    # every alias resolution.
    $screens = @{}
    foreach ($s in [Cmm.Native]::EnumerateScreens()) { $screens[$s.GdiName] = $s }

    # Reverse alias map so callers can see which alias points at which panel.
    $config    = Get-CMMInternalConfig
    $aliasBySerial = @{}
    foreach ($kv in $config.Monitors.GetEnumerator()) {
        $serial = $kv.Value.EdidSerial
        if ($serial) { $aliasBySerial[[string]$serial] = $kv.Key }
    }

    $result = foreach ($p in $paths) {
        $id     = $edid[$p.Uid]
        $serial = if ($id -and $id.Serial) { $id.Serial } else { "" }
        $screen = $screens[$p.GdiName]

        [PSCustomObject]@{
            Alias        = if ($serial -and $aliasBySerial.ContainsKey($serial)) { $aliasBySerial[$serial] } else { $null }
            Model        = if ($id -and $id.Model) { $id.Model } else { $p.Friendly }
            Manufacturer = if ($id) { $id.Manufacturer } else { "" }
            EdidSerial   = $serial
            Uid          = $p.Uid
            Hwid         = $p.Hwid
            GdiName      = $p.GdiName
            Bounds       = if ($screen) { "{0},{1} {2}x{3}" -f $screen.Left, $screen.Top, $screen.Width, $screen.Height } else { $null }
            Primary      = if ($screen) { $screen.Primary } else { $false }
            DevicePath   = $p.DevicePath
        }
    }

    $script:CMMHardwareCache = @($result)
    return $script:CMMHardwareCache
}

function Resolve-CMMMonitor {
    <#
    Internal. Resolves an alias, EDID serial, model name or GDI device name to a live monitor.

    Throws rather than guessing. The previous implementation passed unresolved names straight to
    ControlMyMonitor.exe, which silently substituted the first enumerated monitor -- so a stale
    alias read and wrote the wrong panel while reporting success.
    #>
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [switch]$Refresh
    )

    $hardware = Get-CMMMonitorHardware -Refresh:$Refresh
    if (-not $hardware -or $hardware.Count -eq 0) { throw "No active monitors detected." }

    $config = Get-CMMInternalConfig
    $entry  = $config.Monitors[$Monitor]

    # 1. Configured alias -> EDID serial.
    if ($null -ne $entry) {
        $serial = [string]$entry.EdidSerial
        if ($serial) {
            $match = $hardware | Where-Object { $_.EdidSerial -eq $serial }
            if ($match) { return @($match)[0] }
        }
        # Legacy v1 entry that migration could not resolve.
        if ($entry.LegacyId) {
            throw ("Monitor alias '$Monitor' still holds the legacy id '$($entry.LegacyId)', which no " +
                   "longer maps to a connected display. Run Find-CMMMonitors to re-detect it.")
        }
        throw ("Monitor alias '$Monitor' points at EDID serial '$serial', which is not currently " +
               "connected. Connected: " + (($hardware.EdidSerial | Where-Object { $_ }) -join ', ') + ".")
    }

    # 2. Direct EDID serial.
    $match = $hardware | Where-Object { $_.EdidSerial -and $_.EdidSerial -eq $Monitor }
    if ($match) { return @($match)[0] }

    # 3. Live GDI device name, with or without the \Monitor0 suffix.
    $bare = $Monitor
    $idx  = $Monitor.IndexOf("\Monitor", [System.StringComparison]::OrdinalIgnoreCase)
    if ($idx -gt 0) { $bare = $Monitor.Substring(0, $idx) }
    $match = $hardware | Where-Object { $_.GdiName -eq $bare }
    if ($match) { return @($match)[0] }

    # 4. Model name, only when unambiguous.
    $match = @($hardware | Where-Object { $_.Model -eq $Monitor })
    if ($match.Count -eq 1) { return $match[0] }
    if ($match.Count -gt 1) {
        throw ("Model '$Monitor' matches $($match.Count) connected monitors " +
               "(serials: $(($match.EdidSerial) -join ', ')). Use an alias or EDID serial instead.")
    }

    $known = @()
    $known += ($config.Monitors.Keys | ForEach-Object { "alias '$_'" })
    $known += ($hardware | ForEach-Object { "$($_.Model) [serial $($_.EdidSerial)] on $($_.GdiName)" })
    throw ("Could not resolve monitor '$Monitor'. Known: " + ($known -join '; ') + ".")
}

function Test-CMMConfig {
    <#
    .SYNOPSIS
    Checks that every configured monitor alias resolves to a connected display.

    .DESCRIPTION
    Worth running after moving cables or adding a monitor. Reports aliases that no longer resolve,
    and profiles whose monitors would collide onto a single panel.

    .EXAMPLE
    Test-CMMConfig
    #>
    [CmdletBinding()]
    param()

    $config   = Get-CMMInternalConfig
    $hardware = Get-CMMMonitorHardware -Refresh

    $results = foreach ($kv in $config.Monitors.GetEnumerator()) {
        $status = 'OK'; $detail = ''
        try {
            $m = Resolve-CMMMonitor -Monitor $kv.Key
            $detail = "$($m.Model) on $($m.GdiName)"
        } catch {
            $status = 'BROKEN'
            $detail = ($_.Exception.Message -split "`n")[0]
        }
        [PSCustomObject]@{
            Alias      = $kv.Key
            EdidSerial = $kv.Value.EdidSerial
            Status     = $status
            Detail     = $detail
        }
    }

    $results

    # A profile that resolves two aliases to one panel can never converge -- it would write
    # conflicting values to the same monitor and retry forever.
    foreach ($profileName in $config.Profiles.Keys) {
        $seen = @{}
        foreach ($item in $config.Profiles[$profileName]) {
            try {
                $m   = Resolve-CMMMonitor -Monitor $item.Monitor
                $key = "$($m.EdidSerial)|$($item.VCPCode)"
                if ($seen.ContainsKey($key)) {
                    Write-Warning ("Profile '$profileName' sets VCP $($item.VCPCode) on the same panel " +
                                   "twice ('$($seen[$key])' and '$($item.Monitor)' both resolve to " +
                                   "$($m.Model) serial $($m.EdidSerial)). These settings will fight each other.")
                }
                $seen[$key] = $item.Monitor
            } catch {
                Write-Warning "Profile '$profileName' references unresolvable monitor '$($item.Monitor)'."
            }
        }
    }

    if (($results | Where-Object { $_.Status -eq 'BROKEN' })) {
        Write-Warning "One or more aliases are broken. Run Find-CMMMonitors to re-detect them."
    }
}

# ---------------------------------------------------------------------------
# Config Management
# ---------------------------------------------------------------------------

function Get-CMMInternalConfig {
    <#
    Internal. Reads and normalises config.json, migrating v1 (alias -> "\\.\DISPLAYn\Monitor0")
    to v2 (alias -> { EdidSerial, Model, Uid }). Cached per process.
    #>
    param([switch]$Refresh)

    if (-not $Refresh -and $null -ne $script:CMMConfigCache) { return $script:CMMConfigCache }

    $content = @{ Monitors = @{}; Inputs = @{}; Profiles = @{}; SchemaVersion = $script:CMMSchemaVersion }

    if (Test-Path $script:CMMConfigPath) {
        try {
            $jsonObj = Get-Content -Path $script:CMMConfigPath -Raw | ConvertFrom-Json

            if ($null -ne $jsonObj.Inputs) {
                foreach ($prop in $jsonObj.Inputs.psobject.properties) { $content.Inputs[$prop.Name] = $prop.Value }
            }
            if ($null -ne $jsonObj.Profiles) {
                foreach ($prop in $jsonObj.Profiles.psobject.properties) { $content.Profiles[$prop.Name] = $prop.Value }
            }
            if ($null -ne $jsonObj.Monitors) {
                foreach ($prop in $jsonObj.Monitors.psobject.properties) {
                    $content.Monitors[$prop.Name] = ConvertTo-CMMMonitorEntry -Value $prop.Value
                }
            }
            if ($null -ne $jsonObj.SchemaVersion) { $content.SchemaVersion = [int]$jsonObj.SchemaVersion }
        } catch {
            Write-Warning "Failed to parse config.json. Using an empty config. Error: $_"
        }
    }

    $script:CMMConfigCache = $content
    return $content
}

function ConvertTo-CMMMonitorEntry {
    <#
    Internal. Normalises one Monitors entry to the v2 shape, upgrading legacy string values.
    #>
    param($Value)

    if ($Value -is [string]) {
        # v1: the value was a volatile \\.\DISPLAYn\Monitor0 path. Try to map it to a live panel;
        # if that fails, keep it as LegacyId so Resolve-CMMMonitor can give a precise error.
        $bare = $Value
        $idx  = $Value.IndexOf("\Monitor", [System.StringComparison]::OrdinalIgnoreCase)
        if ($idx -gt 0) { $bare = $Value.Substring(0, $idx) }

        $live = $null
        if ($null -ne $script:CMMHardwareCache) {
            $live = $script:CMMHardwareCache | Where-Object { $_.GdiName -eq $bare } | Select-Object -First 1
        }
        if ($live) {
            return [ordered]@{ EdidSerial = $live.EdidSerial; Model = $live.Model; Uid = $live.Uid }
        }
        return [ordered]@{ EdidSerial = ''; Model = ''; LegacyId = $Value }
    }

    $entry = [ordered]@{
        EdidSerial = [string]$Value.EdidSerial
        Model      = [string]$Value.Model
    }
    if ($null -ne $Value.Uid)      { $entry.Uid      = $Value.Uid }
    if ($null -ne $Value.LegacyId) { $entry.LegacyId = [string]$Value.LegacyId }
    return $entry
}

function Save-CMMInternalConfig {
    param([hashtable]$Config)

    if (-not (Test-Path $script:CMMAppData)) {
        New-Item -ItemType Directory -Path $script:CMMAppData -Force | Out-Null
    }
    $Config.SchemaVersion = $script:CMMSchemaVersion
    $Config | ConvertTo-Json -Depth 6 | Set-Content -Path $script:CMMConfigPath -Encoding UTF8
    $script:CMMConfigCache = $Config
}

function Open-CMMConfig {
    <#
    .SYNOPSIS
    Opens config.json in your default editor.
    #>
    [CmdletBinding()]
    param()
    if (Test-Path $script:CMMConfigPath) {
        Invoke-Item $script:CMMConfigPath
    } else {
        Write-Warning "Config file not found at '$script:CMMConfigPath'. It is created when you first add an alias or profile."
    }
}

function Write-CMMErrorLog {
    param([string]$Message)
    try {
        if (-not (Test-Path $script:CMMAppData)) {
            New-Item -ItemType Directory -Path $script:CMMAppData -Force | Out-Null
        }
        "$(Get-Date -Format 'u'): $Message" | Out-File $script:CMMErrorLog -Append
    } catch { }
}

# ---------------------------------------------------------------------------
# Monitor Aliases
# ---------------------------------------------------------------------------

function Add-CMMMonitorAlias {
    <#
    .SYNOPSIS
    Assigns a friendly name to a monitor, stored against its EDID serial.

    .DESCRIPTION
    -Id accepts an EDID serial, a live \\.\DISPLAYn name, or a model name. Whatever you pass is
    resolved immediately and the panel's EDID serial is what gets persisted, so the alias keeps
    working after Windows renumbers the displays.

    .EXAMPLE
    Add-CMMMonitorAlias -Name "Main" -Id "DEMO000001"

    .EXAMPLE
    Add-CMMMonitorAlias -Name "TopLeft" -Id "\\.\DISPLAY17"
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string]$Id
    )

    $monitor = Resolve-CMMMonitor -Monitor $Id -Refresh
    if (-not $monitor.EdidSerial) {
        Write-Warning ("Monitor '$($monitor.Model)' on $($monitor.GdiName) reports no EDID serial. " +
                       "Falling back to its port UID ($($monitor.Uid)), which is stable per port but " +
                       "changes if you move the cable.")
    }

    if ($PSCmdlet.ShouldProcess("config.json", "Add monitor alias '$Name' -> $($monitor.Model) [$($monitor.EdidSerial)]")) {
        $config = Get-CMMInternalConfig
        $config.Monitors[$Name] = [ordered]@{
            EdidSerial = $monitor.EdidSerial
            Model      = $monitor.Model
            Uid        = $monitor.Uid
        }
        Save-CMMInternalConfig $config
        $script:CMMHardwareCache = $null   # Alias column is now stale.
        Write-Verbose "Monitor alias '$Name' -> $($monitor.Model) [serial $($monitor.EdidSerial)] saved."
    }
}

function Get-CMMMonitorAlias {
    <#
    .SYNOPSIS
    Returns monitor aliases. Omit -Name to list all.
    #>
    [CmdletBinding()]
    param([string]$Name)
    $config = Get-CMMInternalConfig
    if ($Name) { return $config.Monitors[$Name] }
    return $config.Monitors
}

function Remove-CMMMonitorAlias {
    <#
    .SYNOPSIS
    Removes a monitor alias by friendly name.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string]$Name)

    $config = Get-CMMInternalConfig
    if ($config.Monitors.ContainsKey($Name)) {
        if ($PSCmdlet.ShouldProcess("config.json", "Remove monitor alias '$Name'")) {
            $config.Monitors.Remove($Name)
            Save-CMMInternalConfig $config
            $script:CMMHardwareCache = $null
            Write-Verbose "Monitor alias '$Name' removed."
        }
    } else {
        Write-Warning "Monitor alias '$Name' not found."
    }
}

# ---------------------------------------------------------------------------
# Input Aliases
# ---------------------------------------------------------------------------

function Add-CMMInputAlias {
    <#
    .SYNOPSIS
    Assigns a friendly name to an input value (VCP code 60).
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [int]$Value
    )
    if ($PSCmdlet.ShouldProcess("config.json", "Add input alias '$Name' = $Value")) {
        $config = Get-CMMInternalConfig
        $config.Inputs[$Name] = $Value
        Save-CMMInternalConfig $config
        Write-Verbose "Input alias '$Name' saved."
    }
}

function Get-CMMInputAlias {
    <#
    .SYNOPSIS
    Returns input aliases merged with the built-in defaults. Omit -Name to list all.

    .NOTES
    Defaults, overrideable: DisplayPort 1=15, DisplayPort 2=16, HDMI 1=17, HDMI 2=18.
    These are the MCCS input-select values, in decimal.
    #>
    [CmdletBinding()]
    param([string]$Name)

    $config = Get-CMMInternalConfig
    $merged = @{
        "DisplayPort 1" = 15
        "DisplayPort 2" = 16
        "HDMI 1"        = 17
        "HDMI 2"        = 18
    }
    foreach ($key in $config.Inputs.Keys) { $merged[$key] = $config.Inputs[$key] }

    if ($Name) { return $merged[$Name] }
    return $merged
}

function Remove-CMMInputAlias {
    <#
    .SYNOPSIS
    Removes a user-defined input alias. Built-in defaults cannot be removed.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string]$Name)

    $config = Get-CMMInternalConfig
    if ($config.Inputs.ContainsKey($Name)) {
        if ($PSCmdlet.ShouldProcess("config.json", "Remove input alias '$Name'")) {
            $config.Inputs.Remove($Name)
            Save-CMMInternalConfig $config
            Write-Verbose "Input alias '$Name' removed."
        }
    } else {
        Write-Warning "User-defined input alias '$Name' not found. Built-in defaults cannot be removed."
    }
}

# ---------------------------------------------------------------------------
# Core VCP Get / Set
# ---------------------------------------------------------------------------

function Read-CMMVCPValues {
    <#
    Internal. Reads specific VCP codes for specific monitors over one DDC/CI handle per monitor.

    Returns @{ EdidSerial -> @{ 'XX' -> value } }. Codes that the monitor does not answer are
    omitted rather than recorded as zero, so callers can distinguish "unsupported" from "is 0".

    Note there is deliberately no concurrency here: DDC/CI is serialised by the GPU driver, so
    reading three monitors in parallel measured the same as reading them one after another.
    #>
    param(
        [Parameter(Mandatory)] [object[]]$Monitors,
        [Parameter(Mandatory)] [byte[]]$Codes
    )

    Initialize-CMMNative
    $results = @{}

    foreach ($monitor in $Monitors) {
        $state = @{}
        try {
            foreach ($reading in [Cmm.Native]::ReadCodes($monitor.GdiName, $Codes)) {
                if ($reading.Ok) { $state[(Format-CMMVCPCode $reading.Code)] = [int]$reading.Current }
            }
        } catch {
            Write-Verbose "Failed to read VCP codes for '$($monitor.Model)' on $($monitor.GdiName): $_"
        }
        $key = if ($monitor.EdidSerial) { $monitor.EdidSerial } else { $monitor.GdiName }
        $results[$key] = $state
    }

    return $results
}

function Get-CMMValue {
    <#
    .SYNOPSIS
    Returns the current value of a VCP code for a monitor, or $null if it cannot be read.

    .EXAMPLE
    Get-CMMValue -Monitor Main -VCPCode 60
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$VCPCode
    )

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    $code   = ConvertTo-CMMVCPByte -VCPCode $VCPCode

    $reading = @([Cmm.Native]::ReadCodes($target.GdiName, [byte[]]@($code)))[0]
    if (-not $reading.Ok) {
        Write-Verbose "VCP code '$VCPCode' could not be read from '$Monitor' ($($target.GdiName))."
        return $null
    }
    return [int]$reading.Current
}

function Set-CMMValue {
    <#
    .SYNOPSIS
    Sets a VCP code value on a monitor.

    .PARAMETER IfNeeded
    Reads the current value first and skips the write when it already matches.

    .EXAMPLE
    Set-CMMValue -Monitor Main -VCPCode 10 -Value 70
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$VCPCode,
        [Parameter(Mandatory)] [int]$Value,
        [switch]$IfNeeded
    )

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    $code   = ConvertTo-CMMVCPByte -VCPCode $VCPCode

    if ($IfNeeded) {
        $reading = @([Cmm.Native]::ReadCodes($target.GdiName, [byte[]]@($code)))[0]
        if ($reading.Ok -and [int]$reading.Current -eq $Value) {
            Write-Verbose "'$Monitor' VCP $VCPCode already $Value; no write issued."
            return
        }
    }

    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Set VCP $VCPCode = $Value")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($code), [uint32[]]@([uint32]$Value))) {
            Write-Warning "Failed to set VCP $VCPCode = $Value on '$Monitor' ($($target.GdiName))."
        }
    }
}

function Step-CMMValue {
    <#
    .SYNOPSIS
    Increments or decrements a VCP code by a relative amount, clamped to the monitor's maximum.

    .EXAMPLE
    Step-CMMValue -Monitor Main -VCPCode 10 -Value -10
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$VCPCode,
        [Parameter(Mandatory)] [int]$Value
    )

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    $code   = ConvertTo-CMMVCPByte -VCPCode $VCPCode

    $reading = @([Cmm.Native]::ReadCodes($target.GdiName, [byte[]]@($code)))[0]
    if (-not $reading.Ok) {
        Write-Warning "Cannot step VCP $VCPCode on '$Monitor': current value could not be read."
        return
    }

    $next = [int]$reading.Current + $Value
    if ($next -lt 0) { $next = 0 }
    if ($reading.Maximum -gt 0 -and $next -gt [int]$reading.Maximum) { $next = [int]$reading.Maximum }

    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Change VCP $VCPCode from $($reading.Current) to $next")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($code), [uint32[]]@([uint32]$next))) {
            Write-Warning "Failed to set VCP $VCPCode = $next on '$Monitor'."
        }
    }
}

function Switch-CMMValue {
    <#
    .SYNOPSIS
    Cycles a VCP code through a set of values, advancing one step per call.

    .EXAMPLE
    Switch-CMMValue -Monitor Main -VCPCode 60 -Values 15,17
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$VCPCode,
        [Parameter(Mandatory)] [int[]]$Values
    )

    if ($Values.Count -lt 2) { throw "-Values needs at least two values to switch between." }

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    $code   = ConvertTo-CMMVCPByte -VCPCode $VCPCode

    $reading = @([Cmm.Native]::ReadCodes($target.GdiName, [byte[]]@($code)))[0]
    $next    = $Values[0]
    if ($reading.Ok) {
        $idx = [array]::IndexOf($Values, [int]$reading.Current)
        if ($idx -ge 0) { $next = $Values[($idx + 1) % $Values.Count] }
    }

    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Switch VCP $VCPCode to $next")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($code), [uint32[]]@([uint32]$next))) {
            Write-Warning "Failed to set VCP $VCPCode = $next on '$Monitor'."
        }
    }
}

# ---------------------------------------------------------------------------
# Monitor Power
# ---------------------------------------------------------------------------

# VCP D6 (Power Mode): 1 = On, 2 = Standby, 3 = Suspend, 4 = Off (DPMS, recoverable),
# 5 = Off (hard; some panels then need the physical power button). Default to 4.
$script:CMMPowerCode = [byte]0xD6

function Suspend-CMMMonitor {
    <#
    .SYNOPSIS
    Turns off a monitor via DDC/CI power mode.

    .PARAMETER Level
    4 = DPMS off (default, recoverable in software). 5 = hard off, which on some panels can only
    be undone with the physical power button.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [ValidateSet(2, 3, 4, 5)] [int]$Level = 4
    )

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Set power mode $Level (off)")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($script:CMMPowerCode), [uint32[]]@([uint32]$Level))) {
            Write-Warning "Failed to turn off '$Monitor'. The panel may not support VCP D6."
        }
    }
}

function Resume-CMMMonitor {
    <#
    .SYNOPSIS
    Turns a monitor back on via DDC/CI power mode.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string]$Monitor)

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Set power mode 1 (on)")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($script:CMMPowerCode), [uint32[]]@([uint32]1))) {
            Write-Warning "Failed to turn on '$Monitor'. The panel may not support VCP D6."
        }
    }
}

function Switch-CMMMonitorState {
    <#
    .SYNOPSIS
    Toggles a monitor's power state.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [ValidateSet(2, 3, 4, 5)] [int]$OffLevel = 4
    )

    Initialize-CMMNative
    $target  = Resolve-CMMMonitor -Monitor $Monitor
    $reading = @([Cmm.Native]::ReadCodes($target.GdiName, [byte[]]@($script:CMMPowerCode)))[0]

    $next = if ($reading.Ok -and [int]$reading.Current -eq 1) { $OffLevel } else { 1 }
    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Toggle power mode to $next")) {
        if (-not [Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($script:CMMPowerCode), [uint32[]]@([uint32]$next))) {
            Write-Warning "Failed to toggle power on '$Monitor'. The panel may not support VCP D6."
        }
    }
}

# ---------------------------------------------------------------------------
# Monitor Settings Export / Import
# ---------------------------------------------------------------------------

# The MCCS codes worth sweeping when dumping a monitor. Reading every one of the 256 possible
# codes would cost ~30s per monitor; this set covers what panels actually implement.
$script:CMMCommonCodes = @(
    0x02, 0x04, 0x05, 0x08, 0x0C, 0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x52,
    0x60, 0x62, 0x86, 0x8D, 0xAC, 0xAE, 0xB2, 0xB6, 0xC6, 0xC8, 0xCA,
    0xCC, 0xD6, 0xDC, 0xDF, 0xE0, 0xED, 0xFF
)

function Get-CMMMonitorSettings {
    <#
    .SYNOPSIS
    Returns the readable VCP settings for a monitor.

    .DESCRIPTION
    Sweeps the common MCCS codes. Codes the panel does not answer are omitted.

    .EXAMPLE
    Get-CMMMonitorSettings -Monitor Main | Format-Table
    #>
    [CmdletBinding()]
    param([string]$Monitor = "Primary")

    Initialize-CMMNative

    if ($Monitor -eq "Primary") {
        $target = Get-CMMMonitorHardware | Where-Object { $_.Primary } | Select-Object -First 1
        if (-not $target) { $target = @(Get-CMMMonitorHardware)[0] }
    } else {
        $target = Resolve-CMMMonitor -Monitor $Monitor
    }
    if (-not $target) { throw "Could not determine a monitor to read." }

    foreach ($reading in [Cmm.Native]::ReadCodes($target.GdiName, [byte[]]$script:CMMCommonCodes)) {
        if (-not $reading.Ok) { continue }
        [PSCustomObject]@{
            Monitor      = $target.Model
            EdidSerial   = $target.EdidSerial
            VCPCode      = Format-CMMVCPCode $reading.Code
            CurrentValue = [int]$reading.Current
            MaximumValue = [int]$reading.Maximum
        }
    }
}

function Export-CMMConfig {
    <#
    .SYNOPSIS
    Saves a monitor's readable VCP settings to a JSON file.

    .EXAMPLE
    Export-CMMConfig -Monitor Main -Path .\main-settings.json
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$Path
    )

    $target   = Resolve-CMMMonitor -Monitor $Monitor
    $settings = @(Get-CMMMonitorSettings -Monitor $Monitor)
    if ($settings.Count -eq 0) { throw "No readable VCP settings returned for '$Monitor'." }

    if ($PSCmdlet.ShouldProcess($Path, "Export $($settings.Count) settings from '$Monitor'")) {
        [PSCustomObject]@{
            Model      = $target.Model
            EdidSerial = $target.EdidSerial
            Exported   = (Get-Date -Format 'u')
            Settings   = $settings | Select-Object VCPCode, CurrentValue
        } | ConvertTo-Json -Depth 5 | Set-Content -Path $Path -Encoding UTF8
        Write-Output "Exported $($settings.Count) setting(s) from '$Monitor' to '$Path'."
    }
}

function Import-CMMConfig {
    <#
    .SYNOPSIS
    Applies VCP settings from a file produced by Export-CMMConfig.

    .DESCRIPTION
    Read-only and write-once codes are skipped automatically when the write fails. Input select
    (60) is skipped by default because applying it mid-import can switch the panel away from this
    PC; pass -IncludeInput to apply it too.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [Parameter(Mandatory)] [string]$Path,
        [switch]$IncludeInput
    )

    if (-not (Test-Path $Path)) { throw "Settings file '$Path' not found." }

    Initialize-CMMNative
    $target = Resolve-CMMMonitor -Monitor $Monitor
    $data   = Get-Content -Path $Path -Raw | ConvertFrom-Json
    if ($null -eq $data.Settings) { throw "'$Path' does not look like an Export-CMMConfig file (no Settings array)." }

    if ($data.EdidSerial -and $target.EdidSerial -and $data.EdidSerial -ne $target.EdidSerial) {
        Write-Warning ("'$Path' was exported from serial $($data.EdidSerial) but '$Monitor' is " +
                       "$($target.EdidSerial). Applying anyway.")
    }

    $codes = @(); $values = @()
    foreach ($s in $data.Settings) {
        $code = ConvertTo-CMMVCPByte -VCPCode $s.VCPCode
        if ($code -eq 0x60 -and -not $IncludeInput) {
            Write-Verbose "Skipping input select (60); pass -IncludeInput to apply it."
            continue
        }
        $codes  += $code
        $values += [uint32]$s.CurrentValue
    }
    if ($codes.Count -eq 0) { Write-Warning "Nothing to apply from '$Path'."; return }

    if ($PSCmdlet.ShouldProcess("$Monitor ($($target.Model))", "Apply $($codes.Count) settings from '$Path'")) {
        $applied = 0
        foreach ($i in 0..($codes.Count - 1)) {
            if ([Cmm.Native]::WriteCodes($target.GdiName, [byte[]]@($codes[$i]), [uint32[]]@($values[$i]))) {
                $applied++
            } else {
                Write-Verbose "VCP $(Format-CMMVCPCode $codes[$i]) rejected (likely read-only)."
            }
        }
        Write-Output "Applied $applied of $($codes.Count) setting(s) to '$Monitor'."
    }
}

function Get-CMMMonitors {
    <#
    .SYNOPSIS
    Returns all connected monitors, with the stable EDID serial and the current GDI name.

    .EXAMPLE
    Get-CMMMonitors | Format-Table Alias, Model, EdidSerial, GdiName, Primary
    #>
    [CmdletBinding()]
    param([switch]$Refresh)
    Get-CMMMonitorHardware -Refresh:$Refresh
}

# ---------------------------------------------------------------------------
# Input Select
# ---------------------------------------------------------------------------

function Set-CMMInputSelect {
    <#
    .SYNOPSIS
    Switches a monitor's input using a friendly alias name.

    .EXAMPLE
    Set-CMMInputSelect -MonitorName Main -InputName "HDMI 1"
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$MonitorName,
        [Parameter(Mandatory)] [string]$InputName
    )

    $inputValue = Get-CMMInputAlias -Name $InputName
    if ($null -eq $inputValue) {
        throw ("Input alias '$InputName' not found. Use Get-CMMInputAlias to list available inputs, " +
               "or Add-CMMInputAlias to add one.")
    }
    Set-CMMValue -Monitor $MonitorName -VCPCode "60" -Value ([int]$inputValue)
}

# ---------------------------------------------------------------------------
# Profile Management
# ---------------------------------------------------------------------------

function Save-CMMProfile {
    <#
    .SYNOPSIS
    Saves the current VCP state of the given monitors as a named profile.

    .EXAMPLE
    Save-CMMProfile -Name Work
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)] [string]$Name,
        [string[]]$Monitors,
        [string[]]$VCPCodes = @("60")
    )

    $config = Get-CMMInternalConfig

    if (-not $Monitors -or $Monitors.Count -eq 0) {
        $Monitors = @($config.Monitors.Keys)
        if ($Monitors.Count -eq 0) {
            throw "No monitors specified and no aliases configured. Run Find-CMMMonitors first."
        }
    }

    if (-not $PSCmdlet.ShouldProcess("config.json", "Save profile '$Name'")) { return }

    $codes    = [byte[]]@($VCPCodes | ForEach-Object { ConvertTo-CMMVCPByte -VCPCode $_ })
    $targets  = @()
    foreach ($m in $Monitors) {
        try   { $targets += [PSCustomObject]@{ Alias = $m; Monitor = (Resolve-CMMMonitor -Monitor $m) } }
        catch { Write-Warning "Skipping '$m': $($_.Exception.Message)" }
    }
    if ($targets.Count -eq 0) { throw "None of the requested monitors could be resolved." }

    $state       = Read-CMMVCPValues -Monitors ($targets.Monitor) -Codes $codes
    $profileData = @()

    foreach ($t in $targets) {
        $key = if ($t.Monitor.EdidSerial) { $t.Monitor.EdidSerial } else { $t.Monitor.GdiName }
        foreach ($code in $codes) {
            $norm = Format-CMMVCPCode $code
            if ($state[$key].ContainsKey($norm)) {
                $profileData += [ordered]@{ Monitor = $t.Alias; VCPCode = $norm; Value = $state[$key][$norm] }
            } else {
                Write-Warning "Could not read VCP $norm for '$($t.Alias)'. Skipping."
            }
        }
    }

    if ($profileData.Count -eq 0) { throw "Profile '$Name' not saved: no VCP values could be read." }

    $config.Profiles[$Name] = $profileData
    Save-CMMInternalConfig $config
    Write-Output "Profile '$Name' saved with $($profileData.Count) setting(s)."
}

function Get-CMMProfile {
    <#
    .SYNOPSIS
    Returns a saved profile. Omit -Name to list all profiles.
    #>
    [CmdletBinding()]
    param([string]$Name)
    $config = Get-CMMInternalConfig
    if ($Name) { return $config.Profiles[$Name] }
    return $config.Profiles
}

function Remove-CMMProfile {
    <#
    .SYNOPSIS
    Removes a saved profile by name.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string]$Name)

    $config = Get-CMMInternalConfig
    if ($config.Profiles.ContainsKey($Name)) {
        if ($PSCmdlet.ShouldProcess("config.json", "Remove profile '$Name'")) {
            $config.Profiles.Remove($Name)
            Save-CMMInternalConfig $config
            Write-Output "Profile '$Name' removed."
        }
    } else {
        Write-Warning "Profile '$Name' not found."
    }
}

function Invoke-CMMProfile {
    <#
    .SYNOPSIS
    Applies a saved profile.

    .DESCRIPTION
    Reads only the codes the profile actually mentions, skips settings already at target, then
    writes the rest.

    Verification is off by default and that is deliberate. Switching a panel's input away from
    this PC changes the display topology, which invalidates monitor handles and can leave the
    panel unreachable over DDC/CI -- so a "failed" verification after an input switch usually
    means the switch worked. Use -Verify for codes that do not change topology, such as
    brightness or contrast.

    .PARAMETER StateCache
    Pre-read state, keyed by EDID serial, from a caller that has already read the hardware.

    .EXAMPLE
    Invoke-CMMProfile -Name Work

    .EXAMPLE
    Invoke-CMMProfile -Name Bright -Verify
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string]$Name,
        [switch]$Verify,
        [int]$VerifyTimeoutMs = 2000,
        [int]$VerifyPollMs    = 150,
        [int]$RetryCount      = 1,
        [hashtable]$StateCache = $null,
        [switch]$NoVerify        # Retained for compatibility with existing shortcuts; now the default.
    )

    Initialize-CMMNative

    $config      = Get-CMMInternalConfig
    $profileData = $config.Profiles[$Name]
    if ($null -eq $profileData) {
        Write-CMMErrorLog "Invoke-CMMProfile - profile '$Name' not found."
        throw "Profile '$Name' not found."
    }

    # Resolve every monitor up front so a stale alias fails loudly instead of silently
    # retargeting another panel.
    $items = @()
    foreach ($item in $profileData) {
        try {
            $items += [PSCustomObject]@{
                Alias   = $item.Monitor
                Monitor = (Resolve-CMMMonitor -Monitor $item.Monitor)
                Code    = (ConvertTo-CMMVCPByte -VCPCode $item.VCPCode)
                Value   = [int]$item.Value
            }
        } catch {
            Write-CMMErrorLog "Invoke-CMMProfile '$Name' - $($_.Exception.Message)"
            Write-Warning $_.Exception.Message
        }
    }
    if ($items.Count -eq 0) { throw "Profile '$Name' has no resolvable monitors. Run Test-CMMConfig." }

    # Detect aliases that collapse onto one panel -- that profile can never converge.
    $collision = $items | Group-Object { "$($_.Monitor.EdidSerial)|$($_.Code)" } | Where-Object { $_.Count -gt 1 }
    foreach ($c in $collision) {
        Write-Warning ("Profile '$Name' targets the same panel more than once for VCP " +
                       "$(Format-CMMVCPCode $c.Group[0].Code) (aliases: $(($c.Group.Alias) -join ', ')). " +
                       "Run Test-CMMConfig.")
    }

    # Read current state for the codes in play, unless the caller already did.
    $state = $StateCache
    if ($null -eq $state) {
        $uniqueMonitors = $items | Group-Object { $_.Monitor.EdidSerial } | ForEach-Object { $_.Group[0].Monitor }
        $uniqueCodes    = [byte[]]@($items.Code | Sort-Object -Unique)
        $state          = Read-CMMVCPValues -Monitors $uniqueMonitors -Codes $uniqueCodes
    }

    $pending = @()
    foreach ($item in $items) {
        $key  = if ($item.Monitor.EdidSerial) { $item.Monitor.EdidSerial } else { $item.Monitor.GdiName }
        $norm = Format-CMMVCPCode $item.Code
        $current = $null
        if ($state.ContainsKey($key) -and $state[$key].ContainsKey($norm)) { $current = $state[$key][$norm] }

        if ($null -ne $current -and $current -eq $item.Value) {
            Write-Verbose "  Skipping '$($item.Alias)' VCP $norm - already $($item.Value)."
            continue
        }
        Write-Verbose "  Queuing '$($item.Alias)' VCP ${norm}: $current -> $($item.Value)"
        $pending += $item
    }

    if ($pending.Count -eq 0) {
        Write-Verbose "Profile '$Name': all settings already match. Nothing to do."
        return
    }

    # Group writes per monitor so each panel's handle is opened once.
    foreach ($group in $pending | Group-Object { $_.Monitor.GdiName }) {
        $gdi    = $group.Name
        $codes  = [byte[]]@($group.Group.Code)
        $values = [uint32[]]@($group.Group.Value | ForEach-Object { [uint32]$_ })
        Write-Verbose "Writing $($codes.Count) value(s) to '$($group.Group[0].Alias)' ($gdi)..."
        if (-not [Cmm.Native]::WriteCodes($gdi, $codes, $values)) {
            Write-Verbose "One or more writes to '$($group.Group[0].Alias)' were not acknowledged."
        }
    }

    if (-not $Verify) { return }

    # Verified mode: poll until the hardware agrees, instead of sleeping a fixed interval.
    $failed = Wait-CMMProfileConverged -Items $pending -TimeoutMs $VerifyTimeoutMs -PollMs $VerifyPollMs
    for ($attempt = 1; $attempt -le $RetryCount -and $failed.Count -gt 0; $attempt++) {
        Write-Verbose "Retry $attempt of $RetryCount for $($failed.Count) setting(s)..."
        foreach ($group in $failed | Group-Object { $_.Monitor.GdiName }) {
            [void][Cmm.Native]::WriteCodes($group.Name,
                                           [byte[]]@($group.Group.Code),
                                           [uint32[]]@($group.Group.Value | ForEach-Object { [uint32]$_ }))
        }
        $failed = Wait-CMMProfileConverged -Items $failed -TimeoutMs $VerifyTimeoutMs -PollMs $VerifyPollMs
    }

    if ($failed.Count -eq 0) {
        Write-Verbose "Profile '$Name' applied and verified."
        return
    }

    $detail = ($failed | ForEach-Object {
        "  Monitor=$($_.Alias) VCP=$(Format-CMMVCPCode $_.Code) Expected=$($_.Value)"
    }) -join "`n"
    Write-CMMErrorLog "Profile '$Name' verification failed after $RetryCount retry/retries. Failed:`n$detail"
    Write-Warning "Profile '$Name': $($failed.Count) setting(s) did not verify. See '$script:CMMErrorLog'."
}

function Wait-CMMProfileConverged {
    <#
    Internal. Polls the given items until each reads back its expected value or the timeout
    expires. Returns the items that never converged.
    #>
    param(
        [Parameter(Mandatory)] [object[]]$Items,
        [int]$TimeoutMs = 2000,
        [int]$PollMs    = 150
    )

    $deadline  = [datetime]::UtcNow.AddMilliseconds($TimeoutMs)
    $remaining = @($Items)

    while ($remaining.Count -gt 0) {
        $monitors = $remaining | Group-Object { $_.Monitor.EdidSerial } | ForEach-Object { $_.Group[0].Monitor }
        $codes    = [byte[]]@($remaining.Code | Sort-Object -Unique)
        $state    = Read-CMMVCPValues -Monitors $monitors -Codes $codes

        $still = @()
        foreach ($item in $remaining) {
            $key  = if ($item.Monitor.EdidSerial) { $item.Monitor.EdidSerial } else { $item.Monitor.GdiName }
            $norm = Format-CMMVCPCode $item.Code
            $actual = $null
            if ($state.ContainsKey($key) -and $state[$key].ContainsKey($norm)) { $actual = $state[$key][$norm] }
            if ($null -eq $actual -or $actual -ne $item.Value) { $still += $item }
        }

        $remaining = $still
        if ($remaining.Count -eq 0 -or [datetime]::UtcNow -ge $deadline) { break }
        Start-Sleep -Milliseconds $PollMs
    }

    return @($remaining)
}

function Invoke-CMMProfileToggle {
    <#
    .SYNOPSIS
    Reads current monitor state once and toggles between two profiles.

    .DESCRIPTION
    Reads only the VCP codes the two profiles mention, then reuses that single read for both the
    comparison and the apply phase. Defaults to ProfileA when the current state matches neither.

    .EXAMPLE
    Invoke-CMMProfileToggle -ProfileA Work -ProfileB Home
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string]$ProfileA,
        [Parameter(Mandatory)] [string]$ProfileB
    )

    Initialize-CMMNative

    $config = Get-CMMInternalConfig
    $profA  = $config.Profiles[$ProfileA]
    $profB  = $config.Profiles[$ProfileB]
    if ($null -eq $profA) { throw "Profile '$ProfileA' not found." }
    if ($null -eq $profB) { throw "Profile '$ProfileB' not found." }

    # Resolve the union of both profiles once.
    $resolved = @{}
    $codes    = @{}
    foreach ($item in (@($profA) + @($profB))) {
        try {
            $m = Resolve-CMMMonitor -Monitor $item.Monitor
            $key = if ($m.EdidSerial) { $m.EdidSerial } else { $m.GdiName }
            $resolved[$key] = $m
            $codes[(ConvertTo-CMMVCPByte -VCPCode $item.VCPCode)] = $true
        } catch {
            Write-CMMErrorLog "Invoke-CMMProfileToggle - $($_.Exception.Message)"
            Write-Warning $_.Exception.Message
        }
    }
    if ($resolved.Count -eq 0) { throw "Neither profile has a resolvable monitor. Run Test-CMMConfig." }

    Write-Verbose "Reading $($codes.Count) code(s) from $($resolved.Count) monitor(s)..."
    $state = Read-CMMVCPValues -Monitors @($resolved.Values) -Codes ([byte[]]@($codes.Keys | Sort-Object))

    $isActive = {
        param($ProfileItems)
        foreach ($item in $ProfileItems) {
            try { $m = Resolve-CMMMonitor -Monitor $item.Monitor } catch { return $false }
            $key  = if ($m.EdidSerial) { $m.EdidSerial } else { $m.GdiName }
            $norm = Format-CMMVCPCode (ConvertTo-CMMVCPByte -VCPCode $item.VCPCode)
            $actual = $null
            if ($state.ContainsKey($key) -and $state[$key].ContainsKey($norm)) { $actual = $state[$key][$norm] }
            Write-Verbose "  '$($item.Monitor)' VCP ${norm} actual=$actual expected=$([int]$item.Value)"
            if ($null -eq $actual -or $actual -ne [int]$item.Value) { return $false }
        }
        return $true
    }

    if (& $isActive $profA) {
        Write-Verbose "Currently '$ProfileA' - switching to '$ProfileB'."
        Invoke-CMMProfile -Name $ProfileB -StateCache $state
    } else {
        if (& $isActive $profB) {
            Write-Verbose "Currently '$ProfileB' - switching to '$ProfileA'."
        } else {
            Write-Verbose "Matched neither profile - defaulting to '$ProfileA'."
        }
        Invoke-CMMProfile -Name $ProfileA -StateCache $state
    }
}

# ---------------------------------------------------------------------------
# Identification
# ---------------------------------------------------------------------------

function Show-CMMMonitor {
    <#
    .SYNOPSIS
    Shows a temporary full-screen overlay on a monitor so you can identify it.

    .EXAMPLE
    Show-CMMMonitor -Monitor Main
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string]$Monitor,
        [int]$DurationMs = 4000
    )

    $target = Resolve-CMMMonitor -Monitor $Monitor

    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing

    $screen = [System.Windows.Forms.Screen]::AllScreens |
              Where-Object { $_.DeviceName -eq $target.GdiName } |
              Select-Object -First 1

    if (-not $screen) {
        # No Windows screen for this panel: fall back to a brightness flash over DDC/CI.
        Write-Warning "Could not map '$($target.GdiName)' to a Windows screen. Falling back to a brightness flash."
        $current = Get-CMMValue -Monitor $Monitor -VCPCode "10"
        if ($null -ne $current) {
            $flash = if ($current -gt 50) { 0 } else { 100 }
            Set-CMMValue -Monitor $Monitor -VCPCode "10" -Value $flash
            Start-Sleep -Milliseconds $DurationMs
            Set-CMMValue -Monitor $Monitor -VCPCode "10" -Value $current
        } else {
            Write-Warning "Brightness could not be read either; cannot identify '$Monitor'."
        }
        return
    }

    Write-Output "Showing overlay on '$Monitor' ($($target.Model) on $($target.GdiName)) for ${DurationMs}ms..."

    $form                 = New-Object System.Windows.Forms.Form
    $form.StartPosition   = "Manual"
    $form.Location        = $screen.Bounds.Location
    $form.Size            = $screen.Bounds.Size
    $form.FormBorderStyle = "None"
    $form.BackColor       = [System.Drawing.Color]::Black
    $form.Opacity         = 0.85
    $form.TopMost         = $true
    $form.ShowInTaskbar   = $false

    $label           = New-Object System.Windows.Forms.Label
    $label.Text      = "THIS MONITOR:`n$Monitor`n$($target.Model)`nserial $($target.EdidSerial)"
    $label.Font      = New-Object System.Drawing.Font("Consolas", 48, [System.Drawing.FontStyle]::Bold)
    $label.ForeColor = [System.Drawing.Color]::Yellow
    $label.AutoSize  = $false
    $label.Dock      = "Fill"
    $label.TextAlign = "MiddleCenter"
    $form.Controls.Add($label)

    $timer          = New-Object System.Windows.Forms.Timer
    $timer.Interval = $DurationMs
    $timer.Add_Tick({ $form.Close() }.GetNewClosure())

    try {
        $timer.Start()
        $form.ShowDialog() | Out-Null
    } finally {
        $timer.Stop()
        $timer.Dispose()
        $form.Dispose()
    }
}

function Find-CMMMonitors {
    <#
    .SYNOPSIS
    Walks every connected monitor, shows an overlay on each, and lets you assign alias names.

    .DESCRIPTION
    Aliases are stored against the panel's EDID serial, so they survive Windows renumbering the
    displays. Run this after adding a monitor or moving cables.

    .EXAMPLE
    Find-CMMMonitors
    #>
    [CmdletBinding()]
    param()

    $hardware = Get-CMMMonitorHardware -Refresh
    if (-not $hardware -or $hardware.Count -eq 0) {
        Write-Warning "No monitors found."
        return
    }

    $config = Get-CMMInternalConfig

    foreach ($monitor in $hardware) {
        Write-Host "`n=========================================" -ForegroundColor Cyan
        Write-Host "Monitor: $($monitor.Model)" -ForegroundColor Cyan
        Write-Host "Serial:  $($monitor.EdidSerial)" -ForegroundColor Cyan
        Write-Host "Display: $($monitor.GdiName)  (changes over time - not stored)" -ForegroundColor DarkGray
        if ($monitor.Bounds) { Write-Host "Bounds:  $($monitor.Bounds)" -ForegroundColor DarkGray }
        if ($monitor.Alias)  { Write-Host "Currently aliased as: '$($monitor.Alias)'" -ForegroundColor Yellow }

        Show-CMMMonitor -Monitor $monitor.GdiName -DurationMs 4000

        $alias = Read-Host "Enter a friendly name (Enter to skip, 'exit' to stop)"
        if ($alias -eq 'exit') { break }
        if (-not [string]::IsNullOrWhiteSpace($alias)) {
            $config.Monitors[$alias] = [ordered]@{
                EdidSerial = $monitor.EdidSerial
                Model      = $monitor.Model
                Uid        = $monitor.Uid
            }
            Save-CMMInternalConfig $config
            $script:CMMHardwareCache = $null
            Write-Host "Alias '$alias' -> $($monitor.Model) [serial $($monitor.EdidSerial)] saved." -ForegroundColor Green
        }
    }
}

# ---------------------------------------------------------------------------
# Stream Deck Shortcuts
# ---------------------------------------------------------------------------

function New-CMMShortcut {
    <#
    .SYNOPSIS
    Generates a .bat launcher for a CMM action, ready to assign to a Stream Deck button.

    .EXAMPLE
    New-CMMShortcut -Name "ToggleWorkHome" -ProfileA Work -ProfileB Home

    .NOTES
    Replaced by scripts/New-DdcMuxProfileLauncher.ps1, which generates launchers for ddcmux.exe.
    #>
    [CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'Toggle')]
    param(
        [Parameter(Mandatory, Position = 0)] [string]$Name,

        [Parameter(Mandatory, ParameterSetName = 'Toggle')] [string]$ProfileA,
        [Parameter(Mandatory, ParameterSetName = 'Toggle')] [string]$ProfileB,

        [Parameter(Mandatory, ParameterSetName = 'Apply')] [string]$Apply,

        [Parameter(Mandatory, ParameterSetName = 'SetInput')] [string]$SetMonitor,
        [Parameter(Mandatory, ParameterSetName = 'SetInput')] [string]$SetInput,

        [switch]$OpenFolder
    )

    $cmmPs1 = Join-Path (Split-Path $PSScriptRoot -Parent) "CMM.ps1"
    if (-not (Test-Path $cmmPs1)) {
        throw "Wrapper script 'CMM.ps1' not found in the repository root ($cmmPs1)."
    }

    if (-not (Test-Path $script:CMMShortcutsPath)) {
        New-Item -ItemType Directory -Path $script:CMMShortcutsPath -Force | Out-Null
    }

    $safeName = $Name -replace '[\\/:*?"<>|]', '_'
    $batPath  = Join-Path $script:CMMShortcutsPath "$safeName.bat"

    # Not $args -- that is an automatic PowerShell variable.
    #
    # Toggling passes two scalar parameters rather than "-Toggle A B". Under `pwsh -File`
    # PowerShell binds arguments as literal strings, so an array parameter never receives two
    # space-separated tokens: the old form put only "A" into -Toggle and bound "B" to -Apply,
    # which made toggle buttons apply the second profile every press instead of alternating.
    $cmdArgs = switch ($PSCmdlet.ParameterSetName) {
        'Toggle'   { "-ProfileA `"$ProfileA`" -ProfileB `"$ProfileB`"" }
        'Apply'    { "-Apply `"$Apply`"" }
        'SetInput' { "-SetMonitor `"$SetMonitor`" -SetInput `"$SetInput`"" }
    }

    $batContent = @"
@echo off
start "" /b pwsh.exe -WindowStyle Hidden -NoProfile -File `"$cmmPs1`" $cmdArgs
"@

    if ($PSCmdlet.ShouldProcess($batPath, "Create shortcut '$Name'")) {
        $batContent | Set-Content -Path $batPath -Encoding ASCII
        Write-Output "Shortcut created: $batPath"
        Write-Output "Point your Stream Deck 'Open' action at this file."
        if ($OpenFolder) { Open-CMMShortcutsFolder }
    }
}

function Get-CMMShortcut {
    <#
    .SYNOPSIS
    Lists generated Stream Deck shortcut .bat files.
    #>
    [CmdletBinding()]
    param([string]$Name)

    if (-not (Test-Path $script:CMMShortcutsPath)) {
        Write-Verbose "No shortcuts folder found."
        return
    }

    $filter = if ($Name) { "$Name.bat" } else { '*.bat' }
    $files  = Get-ChildItem -Path $script:CMMShortcutsPath -Filter $filter
    if (-not $files) {
        Write-Verbose "No shortcuts found."
        return
    }

    foreach ($file in $files) {
        $command = (Get-Content $file.FullName |
                    Where-Object { $_ -match 'start ""' } |
                    Select-Object -First 1)
        [PSCustomObject]@{
            Name    = $file.BaseName
            Path    = $file.FullName
            Command = if ($command) { $command.Trim() } else { '' }
        }
    }
}

function Remove-CMMShortcut {
    <#
    .SYNOPSIS
    Deletes a generated Stream Deck shortcut .bat file by name.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)] [string]$Name)

    $batPath = Join-Path $script:CMMShortcutsPath "$Name.bat"
    if (Test-Path $batPath) {
        if ($PSCmdlet.ShouldProcess($batPath, "Remove shortcut '$Name'")) {
            Remove-Item $batPath -Force
            Write-Output "Shortcut '$Name' removed."
        }
    } else {
        Write-Warning "Shortcut '$Name' not found at '$batPath'."
    }
}

function Open-CMMShortcutsFolder {
    <#
    .SYNOPSIS
    Opens the shortcuts folder in Explorer.
    #>
    [CmdletBinding()]
    param()
    if (-not (Test-Path $script:CMMShortcutsPath)) {
        New-Item -ItemType Directory -Path $script:CMMShortcutsPath -Force | Out-Null
    }
    Invoke-Item $script:CMMShortcutsPath
}

# ---------------------------------------------------------------------------
# Argument Completers
# ---------------------------------------------------------------------------

if (Get-Command Register-ArgumentCompleter -ErrorAction SilentlyContinue) {

    $monitorCompleter = {
        param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
        (Get-CMMInternalConfig).Monitors.Keys |
            Where-Object { $_ -like "$wordToComplete*" } |
            ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
    }

    $inputCompleter = {
        param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
        (Get-CMMInputAlias).Keys |
            Where-Object { $_ -like "$wordToComplete*" } |
            ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
    }

    $profileCompleter = {
        param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
        (Get-CMMInternalConfig).Profiles.Keys |
            Where-Object { $_ -like "$wordToComplete*" } |
            ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
    }

    $monitorCmds = @(
        'Get-CMMValue','Set-CMMValue','Step-CMMValue','Switch-CMMValue',
        'Suspend-CMMMonitor','Resume-CMMMonitor','Switch-CMMMonitorState',
        'Get-CMMMonitorSettings','Export-CMMConfig','Import-CMMConfig',
        'Show-CMMMonitor','Set-CMMInputSelect','Remove-CMMMonitorAlias'
    )
    foreach ($param in @('Monitor','MonitorName')) {
        Register-ArgumentCompleter -ParameterName $param -CommandName $monitorCmds -ScriptBlock $monitorCompleter
    }

    Register-ArgumentCompleter -ParameterName 'InputName' `
        -CommandName 'Set-CMMInputSelect' -ScriptBlock $inputCompleter

    $profileCmds = @('Invoke-CMMProfile','Save-CMMProfile','Get-CMMProfile','Remove-CMMProfile','Invoke-CMMProfileToggle')
    foreach ($param in @('Name','ProfileA','ProfileB')) {
        Register-ArgumentCompleter -ParameterName $param -CommandName $profileCmds -ScriptBlock $profileCompleter
    }

    $shortcutCompleter = {
        param($commandName, $parameterName, $wordToComplete, $commandAst, $fakeBoundParameters)
        if (Test-Path $script:CMMShortcutsPath) {
            Get-ChildItem -Path $script:CMMShortcutsPath -Filter '*.bat' |
                Where-Object { $_.BaseName -like "$wordToComplete*" } |
                ForEach-Object { [System.Management.Automation.CompletionResult]::new($_.BaseName, $_.BaseName, 'ParameterValue', $_.BaseName) }
        }
    }

    Register-ArgumentCompleter -ParameterName 'Name' `
        -CommandName @('Get-CMMShortcut','Remove-CMMShortcut') -ScriptBlock $shortcutCompleter

    foreach ($param in @('ProfileA','ProfileB','Apply')) {
        Register-ArgumentCompleter -ParameterName $param -CommandName 'New-CMMShortcut' -ScriptBlock $profileCompleter
    }

    Register-ArgumentCompleter -ParameterName 'SetMonitor' -CommandName 'New-CMMShortcut' -ScriptBlock $monitorCompleter
    Register-ArgumentCompleter -ParameterName 'SetInput'   -CommandName 'New-CMMShortcut' -ScriptBlock $inputCompleter
}
