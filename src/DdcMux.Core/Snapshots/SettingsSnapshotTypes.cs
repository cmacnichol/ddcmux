using System.Text.Json.Serialization;

namespace DdcMux.Core;

public sealed class SettingsSnapshot
{
    public int SchemaVersion { get; set; } = 1;

    public DateTimeOffset ExportedAtUtc { get; set; }

    public List<SnapshotMonitor> Monitors { get; set; } = [];
}

public sealed class SnapshotMonitor
{
    public string Alias { get; set; } = "";

    public string EdidSerial { get; set; } = "";

    public string Model { get; set; } = "";

    public List<SnapshotSetting> Settings { get; set; } = [];
}

public sealed class SnapshotSetting
{
    public string Name { get; set; } = "";

    public string Vcp { get; set; } = "";

    public uint Value { get; set; }

    public uint Maximum { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<SnapshotImportPolicy>))]
    public SnapshotImportPolicy ImportPolicy { get; set; }
}
