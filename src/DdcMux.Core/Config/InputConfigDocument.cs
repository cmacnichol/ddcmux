using System.Text.Json;

namespace DdcMux.Core;

/// <summary>Input-switching fields with settings profiles retained as opaque JSON.</summary>
public sealed record InputConfigDocument(
    int SchemaVersion,
    List<string> Sources,
    string? DesiredSource,
    List<MonitorConfig> Monitors,
    JsonElement? SettingsProfiles);

/// <summary>A parsed input-view config and its exact on-disk version.</summary>
public sealed record VersionedInputConfig(
    InputConfigDocument Document,
    ConfigVersion Version,
    byte[]? OriginalBytes);
