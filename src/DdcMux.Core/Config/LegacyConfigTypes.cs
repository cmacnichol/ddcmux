using System.Text.Json;

namespace DdcMux.Core;

/// <summary>
/// Shape of the PowerShell module's config.json. Read-only; this tool never writes it.
/// Monitors is JsonElement because v1 stored a string per alias and v2 stored an object,
/// and both must be distinguished rather than failing to parse.
/// </summary>
public sealed class LegacyConfig
{
    public int SchemaVersion { get; set; }
    public JsonElement Monitors { get; set; }
    public Dictionary<string, List<LegacyProfileEntry>> Profiles { get; set; } = [];
}

public sealed class LegacyProfileEntry
{
    public string Monitor { get; set; } = "";
    public string VCPCode { get; set; } = "";
    public int Value { get; set; }
}

public sealed class LegacyMonitorEntry
{
    public string EdidSerial { get; set; } = "";
    public string Model { get; set; } = "";
    public uint Uid { get; set; }
}
