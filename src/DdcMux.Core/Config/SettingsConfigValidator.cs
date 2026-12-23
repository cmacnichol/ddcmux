namespace DdcMux.Core;

public static class SettingsConfigValidator
{
    public static void Validate(DdcMuxConfig config)
    {
        if (config is null)
            throw new ConfigException("Configuration must not be null.");

        if (config.SettingsProfiles is null)
            throw new ConfigException("Settings profiles collection must not be null.");

        var profileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var profileIndex = 0; profileIndex < config.SettingsProfiles.Count; profileIndex++)
        {
            var profile = config.SettingsProfiles[profileIndex];
            if (profile is null)
                throw new ConfigException($"Settings profile at index {profileIndex} must not be null.");

            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                throw new ConfigException(
                    $"Settings profile at index {profileIndex} must have a non-empty name.");
            }

            if (!profileNames.Add(profile.Name))
            {
                throw new ConfigException(
                    $"Settings profile name '{profile.Name}' is duplicated; names must be unique case-insensitively.");
            }

            if (profile.Monitors is null || profile.Monitors.Count == 0)
                throw new ConfigException($"Settings profile '{profile.Name}' must contain at least one monitor.");

            ValidateMonitors(config, profile);
        }
    }

    private static void ValidateMonitors(DdcMuxConfig config, SettingsProfileConfig profile)
    {
        var serials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var monitorIndex = 0; monitorIndex < profile.Monitors.Count; monitorIndex++)
        {
            var monitor = profile.Monitors[monitorIndex];
            if (monitor is null)
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor at index {monitorIndex} must not be null.");
            }

            if (string.IsNullOrWhiteSpace(monitor.EdidSerial))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor at index {monitorIndex} must have a non-empty EDID serial.");
            }

            if (!serials.Add(monitor.EdidSerial))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' contains duplicate monitor serial '{monitor.EdidSerial}'.");
            }

            if (config.Monitors is null || !config.Monitors.Any(configured =>
                    configured is not null &&
                    string.Equals(
                        configured.EdidSerial,
                        monitor.EdidSerial,
                        StringComparison.OrdinalIgnoreCase)))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' refers to unknown configured monitor serial '{monitor.EdidSerial}'.");
            }

            if (monitor.Settings is null || monitor.Settings.Count == 0)
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' must contain at least one setting.");
            }

            ValidateSettings(profile, monitor);
        }
    }

    private static void ValidateSettings(
        SettingsProfileConfig profile,
        MonitorSettingsConfig monitor)
    {
        var settingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var settingIndex = 0; settingIndex < monitor.Settings.Count; settingIndex++)
        {
            var setting = monitor.Settings[settingIndex];
            if (setting is null)
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' setting at index {settingIndex} must not be null.");
            }

            if (string.IsNullOrWhiteSpace(setting.Name))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' setting at index {settingIndex} must have a non-empty name.");
            }

            if (!settingNames.Add(setting.Name))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' contains duplicate setting '{setting.Name}'.");
            }

            if (!VcpSettingCatalog.TryGet(setting.Name, out var definition))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' contains unknown setting '{setting.Name}'.");
            }

            if (!string.Equals(setting.Name, definition.Name, StringComparison.Ordinal))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' setting '{setting.Name}' must use canonical name '{definition.Name}'.");
            }

            if (definition.SafetyClass is VcpSafetyClass.InputSelection or VcpSafetyClass.Power)
                throw new ConfigException($"Setting '{definition.Name}' is forbidden in settings profiles.");

            if (!definition.WriteEnabled ||
                !definition.AllowedOperations.Contains(ManagedVcpOperation.Profile))
            {
                throw new ConfigException(
                    $"Settings profile '{profile.Name}' monitor '{monitor.EdidSerial}' setting '{setting.Name}' is not write-enabled for profiles.");
            }
        }
    }
}
