using System.Text.Json.Serialization;

namespace DdcMux.Cli;

/// <summary>Stable, NativeAOT-safe wire shapes for the CLI's machine-readable output.</summary>
public sealed record JsonMonitorResult(string Alias, string Vcp, uint Target, string Outcome, string? Detail);
public sealed record JsonSwitchResponse(bool AnyFailed, IReadOnlyList<JsonMonitorResult> Results);
public sealed record JsonListedMonitor(string Alias, string EdidSerial, string Model, uint Uid);
public sealed record JsonListResponse(IReadOnlyList<JsonListedMonitor> Monitors);
public sealed record JsonProfileRow(string Name, int CycleOrder, int MappedMonitors, bool Desired);
public sealed record JsonProfilesResponse(string? DesiredSource, IReadOnlyList<JsonProfileRow> Profiles);
public sealed record JsonStatusRow(string Alias, string Model, uint? Value, string? Source, bool Reachable);
public sealed record JsonStatusResponse(string? DesiredSource, IReadOnlyList<JsonStatusRow> Monitors);
public sealed record JsonDoctorResponse(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);
public sealed record JsonSelfTestRow(string Alias, string Serial, string Outcome, string Detail);
public sealed record JsonSelfTestResponse(bool AnyFailed, IReadOnlyList<JsonSelfTestRow> Monitors);
public sealed record JsonVcpResponse(string Alias, string Vcp, uint Value, uint Maximum);
public sealed record JsonErrorResponse(string Error, int ExitCode);
public sealed record JsonVcpOperationRow(
    string Alias, string EdidSerial, string? Setting, string Vcp,
    uint? Before, uint? Target, uint? Maximum, string Outcome, string? Detail);
public sealed record JsonSettingReading(
    string Name, string Vcp, bool Readable, uint? Value, uint? Maximum,
    bool WriteEnabled, string? Detail);
public sealed record JsonSettingsMonitor(
    string Alias, string EdidSerial, string Model,
    IReadOnlyList<JsonSettingReading> Settings);
public sealed record JsonSettingsInspectResponse(
    IReadOnlyList<JsonSettingsMonitor> Monitors);
public sealed record JsonSettingsAdjustResponse(
    bool AnyFailed, IReadOnlyList<JsonVcpOperationRow> Results);
public sealed record JsonSettingsCycleResponse(
    bool AnyFailed, IReadOnlyList<JsonVcpOperationRow> Results);
public sealed record JsonCapturedSettingRow(
    string Alias, string EdidSerial, string Setting, string Vcp,
    bool Readable, uint? Value, uint? Maximum, string? Detail);
public sealed record JsonSettingsProfileRow(string Name, int MonitorCount, int SettingCount);
public sealed record JsonSettingsProfilesResponse(
    IReadOnlyList<JsonSettingsProfileRow> Profiles);
public sealed record JsonSettingsCaptureResponse(
    string Profile, bool Saved, int MonitorsUpdated, int SettingsCaptured,
    IReadOnlyList<JsonCapturedSettingRow> Results);
public sealed record JsonSettingsApplyResponse(
    string Profile, bool AnyFailed, IReadOnlyList<JsonVcpOperationRow> Results);
public sealed record JsonSettingsDeleteResponse(string Profile, bool Deleted);
public sealed record JsonSettingsExportResponse(
    string Path, int SchemaVersion, int MonitorCount, int SettingCount,
    IReadOnlyList<JsonSettingsMonitor> Monitors);
public sealed record JsonSettingsDiffRow(
    string Alias, string EdidSerial, string Setting, string Vcp,
    uint? Current, uint Target, uint? Maximum, bool Changed,
    string Outcome, string? Detail);
public sealed record JsonSettingsDiffResponse(
    bool AnyChanged, bool AnyFailed, IReadOnlyList<JsonSettingsDiffRow> Results);
public sealed record JsonSettingsImportResponse(
    string Path, bool IncludedInput, bool AnyFailed,
    IReadOnlyList<JsonVcpOperationRow> Results);
public sealed record JsonPowerResponse(
    string Action, bool AnyFailed, IReadOnlyList<JsonVcpOperationRow> Results);
public sealed record JsonIdentificationRow(
    string Alias, string EdidSerial, string Model, string Method,
    int DurationSeconds, string Outcome, string? Detail);
public sealed record JsonIdentifyResponse(
    bool AnyFailed, IReadOnlyList<JsonIdentificationRow> Results);

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(JsonSwitchResponse))]
[JsonSerializable(typeof(JsonListedMonitor))]
[JsonSerializable(typeof(JsonListResponse))]
[JsonSerializable(typeof(JsonProfileRow))]
[JsonSerializable(typeof(JsonProfilesResponse))]
[JsonSerializable(typeof(JsonStatusResponse))]
[JsonSerializable(typeof(JsonDoctorResponse))]
[JsonSerializable(typeof(JsonSelfTestResponse))]
[JsonSerializable(typeof(JsonVcpResponse))]
[JsonSerializable(typeof(JsonErrorResponse))]
[JsonSerializable(typeof(JsonVcpOperationRow))]
[JsonSerializable(typeof(JsonSettingReading))]
[JsonSerializable(typeof(JsonSettingsMonitor))]
[JsonSerializable(typeof(JsonSettingsInspectResponse))]
[JsonSerializable(typeof(JsonSettingsAdjustResponse))]
[JsonSerializable(typeof(JsonSettingsCycleResponse))]
[JsonSerializable(typeof(JsonCapturedSettingRow))]
[JsonSerializable(typeof(JsonSettingsProfileRow))]
[JsonSerializable(typeof(JsonSettingsProfilesResponse))]
[JsonSerializable(typeof(JsonSettingsCaptureResponse))]
[JsonSerializable(typeof(JsonSettingsApplyResponse))]
[JsonSerializable(typeof(JsonSettingsDeleteResponse))]
[JsonSerializable(typeof(JsonSettingsExportResponse))]
[JsonSerializable(typeof(JsonSettingsDiffRow))]
[JsonSerializable(typeof(JsonSettingsDiffResponse))]
[JsonSerializable(typeof(JsonSettingsImportResponse))]
[JsonSerializable(typeof(JsonPowerResponse))]
[JsonSerializable(typeof(JsonIdentificationRow))]
[JsonSerializable(typeof(JsonIdentifyResponse))]
public sealed partial class CliJsonContext : JsonSerializerContext;
