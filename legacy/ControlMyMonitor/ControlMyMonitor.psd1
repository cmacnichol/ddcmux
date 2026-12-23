@{
    RootModule = 'ControlMyMonitor.psm1'
    ModuleVersion = '2.0.0'
    GUID = '1e345b5c-42cc-4171-8b35-3b9cd4f280a3'
    Author = 'cmacnichol'
    CompanyName = 'Unknown'
    Copyright = '(c) 2026 cmacnichol'
    Description = 'Native DDC/CI monitor control for Windows. Monitors are addressed by EDID serial rather than by the volatile \\.\DISPLAYn ordinal. Provides alias management, VCP get/set, profile save/apply, visual monitor identification, and Stream Deck integration. No external executable required.'
    PowerShellVersion = '5.1'
    FunctionsToExport = @(
        # Hardware & diagnostics
        'Get-CMMMonitors',
        'Get-CMMMonitorHardware',
        'Test-CMMConfig',
        # Aliases
        'Add-CMMMonitorAlias',
        'Get-CMMMonitorAlias',
        'Remove-CMMMonitorAlias',
        'Add-CMMInputAlias',
        'Get-CMMInputAlias',
        'Remove-CMMInputAlias',
        # Core VCP
        'Get-CMMValue',
        'Set-CMMValue',
        'Step-CMMValue',
        'Switch-CMMValue',
        # Power
        'Suspend-CMMMonitor',
        'Resume-CMMMonitor',
        'Switch-CMMMonitorState',
        # Settings import/export
        'Export-CMMConfig',
        'Import-CMMConfig',
        'Open-CMMConfig',
        'Get-CMMMonitorSettings',
        # Input select
        'Set-CMMInputSelect',
        # Profiles
        'Save-CMMProfile',
        'Get-CMMProfile',
        'Remove-CMMProfile',
        'Invoke-CMMProfile',
        'Invoke-CMMProfileToggle',
        # Identification
        'Show-CMMMonitor',
        'Find-CMMMonitors',
        # Stream Deck shortcuts
        'New-CMMShortcut',
        'Get-CMMShortcut',
        'Remove-CMMShortcut',
        'Open-CMMShortcutsFolder'
    )
    CmdletsToExport = @()
    VariablesToExport = @()
    AliasesToExport = @()
    FileList = @(
        'ControlMyMonitor.psm1',
        'ControlMyMonitor.psd1',
        'CmmNative.cs'
    )
}
