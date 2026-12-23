namespace DdcMux.Core;

/// <summary>One input on one monitor. A null Label means the input exists but nothing is
/// attached, which is deliberately different from the input being unknown.</summary>
public sealed class InputMapping
{
    public uint Value { get; set; }
    public string? Label { get; set; }
}

public sealed class MonitorConfig
{
    public string Alias { get; set; } = "";

    /// <summary>Stable identity. Never store a GDI device name here - Windows renumbers them.</summary>
    public string EdidSerial { get; set; } = "";

    public string Model { get; set; } = "";

    /// <summary>Port UID. Informational only; the serial is the identity.</summary>
    public uint Uid { get; set; }

    public List<InputMapping> Inputs { get; set; } = [];

    public uint? InputForLabel(string label)
    {
        foreach (var i in Inputs)
            if (i.Label is not null && string.Equals(i.Label, label, StringComparison.OrdinalIgnoreCase))
                return i.Value;
        return null;
    }

    public string? LabelForInput(uint value)
    {
        foreach (var i in Inputs)
            if (i.Value == value) return i.Label;
        return null;
    }
}

public sealed class SettingsProfileConfig
{
    public string Name { get; set; } = "";
    public List<MonitorSettingsConfig> Monitors { get; set; } = [];
}

public sealed class MonitorSettingsConfig
{
    public string EdidSerial { get; set; } = "";
    public List<SettingValueConfig> Settings { get; set; } = [];
}

public sealed class SettingValueConfig
{
    public string Name { get; set; } = "";
    public uint Value { get; set; }
}

public sealed class DdcMuxConfig
{
    public int SchemaVersion { get; set; } = 4;

    /// <summary>Canonical source labels. Every non-null InputMapping.Label must appear here.</summary>
    public List<string> Sources { get; set; } = [];

    /// <summary>Last source asked for, used for opportunistic reconciliation.</summary>
    public string? DesiredSource { get; set; }

    public List<MonitorConfig> Monitors { get; set; } = [];

    public List<SettingsProfileConfig> SettingsProfiles { get; set; } = [];

    public MonitorConfig? FindByAlias(string alias)
    {
        foreach (var m in Monitors)
            if (string.Equals(m.Alias, alias, StringComparison.OrdinalIgnoreCase)) return m;
        return null;
    }

    public MonitorConfig? FindBySerial(string serial)
    {
        foreach (var m in Monitors)
            if (string.Equals(m.EdidSerial, serial, StringComparison.OrdinalIgnoreCase)) return m;
        return null;
    }
}

public sealed class ConfigException(string message, Exception? inner = null)
    : Exception(message, inner);
