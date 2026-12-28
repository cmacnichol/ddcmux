using System.Text.Json;

namespace DdcMux.Core;

public sealed record MigrationResult(
    DdcMuxConfig Config,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

public static class ConfigMigration
{
    public static string Version3BackupPath(string configPath) =>
        Path.ChangeExtension(configPath, "v3.bak");

    internal static DdcMuxConfig FromVersionThree(DdcMuxConfig config)
    {
        if (config.SchemaVersion != 3)
            return config;

        config.SchemaVersion = 4;
        config.SettingsProfiles = [];
        return config;
    }

    internal static InputConfigDocument FromVersionThree(InputConfigDocument document)
    {
        if (document.SchemaVersion != 3)
            return document;

        using var emptyProfiles = JsonDocument.Parse("[]");
        return document with
        {
            SchemaVersion = 4,
            SettingsProfiles = emptyProfiles.RootElement.Clone()
        };
    }

    public static bool NeedsMigration(string legacyPath, string targetPath)
        => !File.Exists(targetPath) && File.Exists(legacyPath);

    /// <summary>
    /// Loads a legacy-only configuration for use by the current command without publishing the
    /// native target. Interactive setup can therefore be cancelled or fail without changing
    /// either file; the command that succeeds owns the eventual save.
    /// </summary>
    public static MigrationResult? LoadFileIfNeeded(string legacyPath, string targetPath)
    {
        using var migrationLock = ConfigFileLock.Acquire(
            targetPath,
            TimeSpan.FromSeconds(30));

        if (!NeedsMigration(legacyPath, targetPath))
            return null;

        return FromLegacyJson(ReadLegacyJson(legacyPath));
    }

    /// <summary>
    /// Migrates a legacy file exactly once. The target-specific named mutex covers separate ddcmux
    /// processes; the second check after acquisition prevents a waiter from repeating completed
    /// work. A result with errors is returned without saving so the caller can report the conflicts.
    /// </summary>
    public static MigrationResult? MigrateFileIfNeeded(string legacyPath, string targetPath)
    {
        using var migrationLock = ConfigFileLock.Acquire(
            targetPath,
            TimeSpan.FromSeconds(30));

        if (!NeedsMigration(legacyPath, targetPath))
            return null;

        var result = FromLegacyJson(ReadLegacyJson(legacyPath));
        if (result.Errors.Count == 0)
            ConfigStore.SaveWhileLocked(result.Config, targetPath);

        return result;
    }

    private static string ReadLegacyJson(string legacyPath)
    {
        try
        {
            return File.ReadAllText(legacyPath);
        }
        catch (Exception ex) when (ex is not ConfigException)
        {
            throw new ConfigException(
                $"Could not read legacy config '{legacyPath}': {ex.Message}",
                ex);
        }
    }

    public static MigrationResult FromLegacyJson(string json)
    {
        LegacyConfig legacy;
        try
        {
            legacy = JsonSerializer.Deserialize(json, DdcMuxJsonContext.Default.LegacyConfig)
                     ?? new LegacyConfig();
        }
        catch (JsonException ex)
        {
            throw InvalidLegacyConfig(ex);
        }

        var warnings = new List<string>();
        var errors = new List<string>();

        // A v3 config has the monitor array already. Preserve it unchanged so migration is
        // idempotent when a caller hands it an already-migrated config.
        if (legacy.Monitors.ValueKind == JsonValueKind.Array)
        {
            try
            {
                var existing = JsonSerializer.Deserialize(json, DdcMuxJsonContext.Default.DdcMuxConfig)
                               ?? new DdcMuxConfig();
                return new MigrationResult(existing, warnings, errors);
            }
            catch (JsonException ex)
            {
                throw InvalidLegacyConfig(ex);
            }
        }

        var config = new DdcMuxConfig { SchemaVersion = 3 };

        if (legacy.Monitors.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in legacy.Monitors.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    warnings.Add(
                        $"Monitor alias '{prop.Name}' uses the old display-ordinal format " +
                        $"('{prop.Value.GetString()}'), which cannot be mapped to a panel. " +
                        "Run 'ddcmux setup' to re-detect it.");
                    continue;
                }

                LegacyMonitorEntry? entry;
                try
                {
                    entry = prop.Value.Deserialize(DdcMuxJsonContext.Default.LegacyMonitorEntry);
                }
                catch (JsonException)
                {
                    warnings.Add(
                        $"Monitor alias '{prop.Name}' is not in a format this version can read and " +
                        "cannot be migrated. Run 'ddcmux setup' to re-detect it.");
                    continue;
                }

                if (entry is null || string.IsNullOrWhiteSpace(entry.EdidSerial))
                {
                    warnings.Add(
                        $"Monitor alias '{prop.Name}' has no EDID serial and cannot be migrated. " +
                        "Run 'ddcmux setup' to re-detect it.");
                    continue;
                }

                config.Monitors.Add(new MonitorConfig
                {
                    Alias = prop.Name,
                    EdidSerial = entry.EdidSerial,
                    Model = entry.Model ?? "",
                    Uid = entry.Uid
                });
            }
        }

        var claimedBy = new Dictionary<(string Alias, uint Value), string>();

        foreach (var (profileName, entries) in legacy.Profiles ?? [])
        {
            var assignedInProfile = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            bool profileContributed = false;

            foreach (var entry in entries ?? [])
            {
                if (entry is null)
                {
                    warnings.Add($"Profile '{profileName}' has an empty entry; skipped.");
                    continue;
                }

                if (!VcpCode.TryParse(entry.VCPCode, out var code))
                {
                    warnings.Add($"Profile '{profileName}' has an unparseable VCP code " +
                                 $"'{entry.VCPCode}'; skipped.");
                    continue;
                }

                if (code != VcpCode.InputSelect)
                {
                    warnings.Add($"Profile '{profileName}' sets VCP {VcpCode.Format(code)} on " +
                                 $"'{entry.Monitor}', which is not input select. The source model " +
                                 "only covers input switching, so this entry was dropped. Use " +
                                 "'ddcmux set' for other codes.");
                    continue;
                }

                var monitor = entry.Monitor is null ? null : config.FindByAlias(entry.Monitor);
                if (monitor is null)
                {
                    warnings.Add($"Profile '{profileName}' references monitor '{entry.Monitor}', " +
                                 "which has no usable identity; entry skipped.");
                    continue;
                }

                if (entry.Value < 0)
                {
                    warnings.Add($"Profile '{profileName}' has an invalid input value " +
                                 $"({entry.Value}) for monitor '{entry.Monitor}'; skipped.");
                    continue;
                }

                var value = (uint)entry.Value;

                if (assignedInProfile.TryGetValue(monitor.Alias, out var already) && already != value)
                {
                    errors.Add($"Profile '{profileName}' assigns monitor '{monitor.Alias}' two " +
                               $"different inputs ({already} and {value}). A source maps to exactly " +
                               "one input per monitor, so this profile cannot be inverted.");
                    continue;
                }
                assignedInProfile[monitor.Alias] = value;

                var key = (monitor.Alias, value);
                if (claimedBy.TryGetValue(key, out var owner) && owner != profileName)
                {
                    errors.Add($"Input {value} on monitor '{monitor.Alias}' is claimed by both " +
                               $"'{owner}' and '{profileName}'. One input cannot carry two sources.");
                    continue;
                }
                claimedBy[key] = profileName;

                var existing = monitor.Inputs.FirstOrDefault(i => i.Value == value);
                if (existing is null)
                    monitor.Inputs.Add(new InputMapping { Value = value, Label = profileName });
                else
                    existing.Label = profileName;

                profileContributed = true;
            }

            if (profileContributed && !config.Sources.Contains(profileName))
                config.Sources.Add(profileName);
        }

        foreach (var m in config.Monitors)
            m.Inputs.Sort((a, b) => a.Value.CompareTo(b.Value));

        return new MigrationResult(config, warnings, errors);
    }

    private static ConfigException InvalidLegacyConfig(JsonException exception) =>
        new($"The PowerShell version's config could not be read: {exception.Message}", exception);
}
