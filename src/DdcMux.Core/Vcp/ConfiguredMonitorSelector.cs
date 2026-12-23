namespace DdcMux.Core;

/// <summary>A configured monitor resolved against one fresh hardware topology.</summary>
public sealed record SelectedMonitor(
    string Alias,
    MonitorIdentity Identity,
    string? GdiName,
    string Model,
    bool Present);

/// <summary>Limits direct settings operations to configured monitor aliases.</summary>
public sealed class ConfiguredMonitorSelector(IMonitorHardware hardware)
{
    public IReadOnlyList<SelectedMonitor> Select(DdcMuxConfig config, string? alias, bool all)
    {
        var hasAlias = !string.IsNullOrWhiteSpace(alias);
        if (hasAlias == all)
        {
            throw new ConfigException(
                "Specify exactly one configured monitor alias or use --all.");
        }

        ValidateConfiguredMonitors(config.Monitors);

        IReadOnlyList<MonitorConfig> configured;
        if (all)
        {
            configured = config.Monitors;
        }
        else
        {
            var monitor = config.FindByAlias(alias!);
            if (monitor is null)
                throw new ConfigException($"Unknown configured monitor alias '{alias}'.");
            configured = [monitor];
        }

        var live = hardware.Enumerate();
        var duplicate = live
            .GroupBy(monitor => monitor.Identity.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ConfigException(
                $"EDID serial '{duplicate.Key}' was detected more than once. " +
                "Resolve the duplicate live monitor identities before applying settings.");
        }

        var liveBySerial = live.ToDictionary(
            monitor => monitor.Identity.EdidSerial,
            StringComparer.OrdinalIgnoreCase);
        var selected = new List<SelectedMonitor>(configured.Count);
        foreach (var saved in configured)
        {
            if (liveBySerial.TryGetValue(saved.EdidSerial, out var current))
            {
                selected.Add(new SelectedMonitor(
                    saved.Alias,
                    current.Identity,
                    current.GdiName,
                    current.Identity.Model,
                    Present: true));
                continue;
            }

            selected.Add(new SelectedMonitor(
                saved.Alias,
                new MonitorIdentity(saved.EdidSerial, saved.Model, saved.Uid),
                GdiName: null,
                saved.Model,
                Present: false));
        }

        return selected;
    }

    private static void ValidateConfiguredMonitors(IReadOnlyList<MonitorConfig> monitors)
    {
        var blankSerial = monitors.FirstOrDefault(monitor =>
            string.IsNullOrWhiteSpace(monitor.EdidSerial));
        if (blankSerial is not null)
        {
            throw new ConfigException(
                $"Configured monitor alias '{blankSerial.Alias}' has a blank EDID serial.");
        }

        var duplicateSerial = monitors
            .GroupBy(monitor => monitor.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateSerial is not null)
        {
            throw new ConfigException(
                $"EDID serial '{duplicateSerial.Key}' is configured more than once.");
        }

        var duplicateAlias = monitors
            .GroupBy(monitor => monitor.Alias, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateAlias is not null)
        {
            throw new ConfigException(
                $"Configured monitor alias '{duplicateAlias.Key}' is used more than once.");
        }
    }
}
