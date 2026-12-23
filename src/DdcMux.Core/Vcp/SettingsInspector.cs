namespace DdcMux.Core;

/// <summary>A curated, read-only snapshot of one managed VCP setting.</summary>
public sealed record SettingReading(
    string Name,
    byte Code,
    bool Readable,
    uint? Value,
    uint? Maximum,
    bool WriteEnabled,
    string? Detail);

/// <summary>The managed settings observed for one configured monitor.</summary>
public sealed record InspectedMonitor(
    string Alias,
    string EdidSerial,
    string Model,
    IReadOnlyList<SettingReading> Settings);

/// <summary>Reads the curated inspectable catalog once per present configured monitor.</summary>
public sealed class SettingsInspector(IMonitorHardware hardware)
{
    private const string AbsentDetail = "Monitor is not connected or is powered off.";
    private const string MissingReferenceDetail = "Monitor has no active display reference.";
    private const string UnreadableDetail = "The monitor did not answer this setting read.";

    public IReadOnlyList<InspectedMonitor> Inspect(
        IReadOnlyList<SelectedMonitor> monitors,
        IReadOnlyList<VcpSettingDefinition> settings)
    {
        var inspectable = settings
            .Where(setting => setting.AllowedOperations.Contains(ManagedVcpOperation.Inspect))
            .ToArray();
        var inspected = new List<InspectedMonitor>(monitors.Count);

        foreach (var monitor in monitors)
        {
            IReadOnlyList<SettingReading> readings;
            if (!monitor.Present)
            {
                readings = Unavailable(inspectable, AbsentDetail);
            }
            else if (string.IsNullOrWhiteSpace(monitor.GdiName))
            {
                readings = Unavailable(inspectable, MissingReferenceDetail);
            }
            else
            {
                var rawReadings = hardware.ReadMany(
                    new MonitorRef(monitor.GdiName),
                    inspectable.Select(setting => setting.Code).ToArray());
                readings = CreateReadings(inspectable, rawReadings);
            }

            inspected.Add(new InspectedMonitor(
                monitor.Alias,
                monitor.Identity.EdidSerial,
                monitor.Model,
                readings));
        }

        return inspected;
    }

    private static IReadOnlyList<SettingReading> CreateReadings(
        IReadOnlyList<VcpSettingDefinition> settings,
        IReadOnlyList<VcpReading> rawReadings)
    {
        var readings = new List<SettingReading>(settings.Count);
        for (var index = 0; index < settings.Count; index++)
        {
            var setting = settings[index];
            var raw = index < rawReadings.Count ? rawReadings[index] : default;
            readings.Add(raw.Ok
                ? new SettingReading(
                    setting.Name,
                    setting.Code,
                    Readable: true,
                    raw.Current,
                    raw.Maximum,
                    setting.WriteEnabled,
                    Detail: null)
                : new SettingReading(
                    setting.Name,
                    setting.Code,
                    Readable: false,
                    Value: null,
                    Maximum: null,
                    setting.WriteEnabled,
                    UnreadableDetail));
        }

        return readings;
    }

    private static IReadOnlyList<SettingReading> Unavailable(
        IReadOnlyList<VcpSettingDefinition> settings,
        string detail)
        => settings.Select(setting => new SettingReading(
            setting.Name,
            setting.Code,
            Readable: false,
            Value: null,
            Maximum: null,
            setting.WriteEnabled,
            detail)).ToArray();
}
