using System.Text.Json;
using System.Text.Json.Serialization;

namespace DdcMux.Core;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SettingsSnapshot))]
[JsonSerializable(typeof(SnapshotMonitor))]
[JsonSerializable(typeof(SnapshotSetting))]
[JsonSerializable(typeof(SnapshotImportPolicy))]
[JsonSerializable(typeof(List<SnapshotMonitor>))]
[JsonSerializable(typeof(List<SnapshotSetting>))]
public sealed partial class SettingsSnapshotJsonContext : JsonSerializerContext;
