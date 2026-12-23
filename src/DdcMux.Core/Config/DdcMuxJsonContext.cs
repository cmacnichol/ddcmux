using System.Text.Json;
using System.Text.Json.Serialization;

namespace DdcMux.Core;

/// <summary>
/// Source-generated serialization. NativeAOT trims reflection-based JSON away, so every type
/// that crosses the JSON boundary must be declared here. Adding a config type without adding
/// it here fails at runtime in the published binary but works under `dotnet run` - so always
/// exercise config changes through the published exe.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DdcMuxConfig))]
[JsonSerializable(typeof(InputConfigDocument))]
[JsonSerializable(typeof(MonitorConfig))]
[JsonSerializable(typeof(InputMapping))]
[JsonSerializable(typeof(SettingsProfileConfig))]
[JsonSerializable(typeof(MonitorSettingsConfig))]
[JsonSerializable(typeof(SettingValueConfig))]
[JsonSerializable(typeof(LegacyConfig))]
[JsonSerializable(typeof(LegacyProfileEntry))]
[JsonSerializable(typeof(LegacyMonitorEntry))]
[JsonSerializable(typeof(List<LegacyProfileEntry>))]
[JsonSerializable(typeof(Dictionary<string, List<LegacyProfileEntry>>))]
public sealed partial class DdcMuxJsonContext : JsonSerializerContext;
