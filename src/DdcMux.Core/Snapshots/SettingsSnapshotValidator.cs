using System.Globalization;

namespace DdcMux.Core;

public static class SettingsSnapshotValidator
{
    public static void Validate(SettingsSnapshot snapshot)
    {
        if (snapshot is null)
            throw new ConfigException("Settings snapshot must not be null.");

        if (snapshot.SchemaVersion != 1)
            throw new ConfigException($"Unsupported settings snapshot schema version '{snapshot.SchemaVersion}'.");

        if (snapshot.ExportedAtUtc == default)
            throw new ConfigException("Settings snapshot export timestamp must be present.");

        if (snapshot.Monitors is null)
            throw new ConfigException("Settings snapshot monitors collection must not be null.");

        if (snapshot.Monitors.Count == 0)
            throw new ConfigException("Settings snapshot must contain at least one monitor.");

        var serials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var monitorIndex = 0; monitorIndex < snapshot.Monitors.Count; monitorIndex++)
        {
            var monitor = snapshot.Monitors[monitorIndex];
            if (monitor is null)
                throw new ConfigException($"Settings snapshot monitor at index {monitorIndex} must not be null.");

            if (string.IsNullOrWhiteSpace(monitor.EdidSerial))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor at index {monitorIndex} must have a non-empty EDID serial.");
            }

            if (!serials.Add(monitor.EdidSerial))
            {
                throw new ConfigException(
                    $"Settings snapshot contains duplicate monitor serial '{monitor.EdidSerial}'.");
            }

            ValidateSettings(monitor);
        }
    }

    private static void ValidateSettings(SnapshotMonitor monitor)
    {
        if (monitor.Settings is null)
            throw new ConfigException($"Settings snapshot monitor '{monitor.EdidSerial}' settings collection must not be null.");

        if (monitor.Settings.Count == 0)
            throw new ConfigException($"Settings snapshot monitor '{monitor.EdidSerial}' must contain at least one setting.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var settingIndex = 0; settingIndex < monitor.Settings.Count; settingIndex++)
        {
            var setting = monitor.Settings[settingIndex];
            if (setting is null)
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting at index {settingIndex} must not be null.");
            }

            if (string.IsNullOrWhiteSpace(setting.Name))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting at index {settingIndex} must have a non-empty name.");
            }

            if (!names.Add(setting.Name))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' contains duplicate setting '{setting.Name}'.");
            }

            if (!VcpSettingCatalog.TryGet(setting.Name, out var namedDefinition))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' contains unknown setting '{setting.Name}'.");
            }

            if (!TryGetVcpDefinition(setting.Vcp, out var codedDefinition))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' contains unknown VCP code '{setting.Vcp}'.");
            }

            if (namedDefinition.SafetyClass == VcpSafetyClass.Power ||
                codedDefinition.SafetyClass == VcpSafetyClass.Power)
            {
                throw new ConfigException("Settings snapshots must not contain the power setting.");
            }

            if (!string.Equals(namedDefinition.Name, codedDefinition.Name, StringComparison.Ordinal))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting name '{setting.Name}' does not match VCP code '{setting.Vcp}' ('{codedDefinition.Name}').");
            }

            var canonicalVcp = namedDefinition.Code.ToString("X2", CultureInfo.InvariantCulture);
            if (!string.Equals(setting.Vcp, canonicalVcp, StringComparison.Ordinal))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' must use canonical VCP code '{canonicalVcp}'.");
            }

            if (!string.Equals(setting.Name, namedDefinition.Name, StringComparison.Ordinal))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' must use canonical name '{namedDefinition.Name}'.");
            }

            if (!namedDefinition.AllowedOperations.Contains(ManagedVcpOperation.Snapshot))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' is not readable for snapshots.");
            }

            if (!Enum.IsDefined(setting.ImportPolicy))
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' has invalid import policy '{(int)setting.ImportPolicy}'.");
            }

            if (setting.ImportPolicy != namedDefinition.ImportPolicy)
            {
                throw new ConfigException(
                    $"Settings snapshot monitor '{monitor.EdidSerial}' setting '{setting.Name}' import policy '{setting.ImportPolicy}' does not match catalog policy '{namedDefinition.ImportPolicy}'.");
            }
        }
    }

    private static bool TryGetVcpDefinition(string vcp, out VcpSettingDefinition definition)
    {
        if (vcp is not null &&
            vcp.Length == 2 &&
            byte.TryParse(vcp, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) &&
            VcpSettingCatalog.TryGet(code, out definition!))
        {
            return true;
        }

        definition = null!;
        return false;
    }
}
