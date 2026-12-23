using System.Globalization;
using System.Text.Json;

namespace DdcMux.Core;

public sealed record SnapshotExport(
    SettingsSnapshot Snapshot,
    IReadOnlyList<InspectedMonitor> Inspection);

/// <summary>A read-only comparison between one snapshot setting and its live monitor value.</summary>
public sealed record SettingsDiffResult(
    string Alias,
    string EdidSerial,
    string Setting,
    byte Code,
    uint? Current,
    uint Target,
    uint? Maximum,
    bool Changed,
    VcpOperationOutcome Outcome,
    string? Detail);

/// <summary>
/// Builds versioned, serial-bound snapshots from a caller-held hardware phase and publishes them
/// without coupling snapshot files to configuration storage.
/// </summary>
public sealed class SettingsSnapshotService
{
    private const string AbsentDetail = "Monitor is not connected or is powered off.";
    private const string MissingReferenceDetail = "Monitor has no active display reference.";
    private const string UnreadableDetail = "The monitor did not answer this setting read.";
    private const string InvalidBoundsDetail = "The monitor reported a current value above its maximum.";

    public SnapshotExport Export(
        IReadOnlyList<SelectedMonitor> monitors,
        IMonitorHardware hardware,
        DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        ArgumentNullException.ThrowIfNull(hardware);

        var settings = VcpSettingCatalog.All
            .Where(setting => setting.AllowedOperations.Contains(ManagedVcpOperation.Snapshot))
            .ToArray();
        var inspection = new SettingsInspector(hardware).Inspect(monitors, settings);
        var snapshot = new SettingsSnapshot
        {
            ExportedAtUtc = exportedAtUtc,
            Monitors =
            [
                .. inspection
                    .Select(ToSnapshotMonitor)
                    .Where(monitor => monitor.Settings.Count > 0)
            ]
        };

        SettingsSnapshotValidator.Validate(snapshot);
        return new SnapshotExport(snapshot, inspection);
    }

    /// <summary>
    /// Compares a complete snapshot against the caller-selected live monitors. Matching uses EDID
    /// serials exclusively; snapshot aliases and models remain diagnostics and never retarget reads.
    /// </summary>
    public IReadOnlyList<SettingsDiffResult> Diff(
        SettingsSnapshot snapshot,
        IReadOnlyList<SelectedMonitor> targets,
        IMonitorHardware hardware)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(hardware);
        SettingsSnapshotValidator.Validate(snapshot);

        var targetsBySerial = targets
            .GroupBy(target => target.Identity.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var results = new List<SettingsDiffResult>();
        foreach (var snapshotMonitor in snapshot.Monitors)
        {
            var settings = snapshotMonitor.Settings
                .Select(setting => (Setting: setting, Definition: VcpSettingCatalog.Require(setting.Name)))
                .ToArray();
            if (!targetsBySerial.TryGetValue(snapshotMonitor.EdidSerial, out var target))
            {
                AddUnavailable(results, snapshotMonitor.Alias, snapshotMonitor.EdidSerial, settings,
                    VcpOperationOutcome.Absent, AbsentDetail);
                continue;
            }
            if (!target.Present)
            {
                AddUnavailable(results, target.Alias, target.Identity.EdidSerial, settings,
                    VcpOperationOutcome.Absent, AbsentDetail);
                continue;
            }
            if (string.IsNullOrWhiteSpace(target.GdiName))
            {
                AddUnavailable(results, target.Alias, target.Identity.EdidSerial, settings,
                    VcpOperationOutcome.Unsupported, MissingReferenceDetail);
                continue;
            }

            IReadOnlyList<VcpReading> readings;
            try
            {
                readings = hardware.ReadMany(
                    new MonitorRef(target.GdiName),
                    settings.Select(item => item.Definition.Code).ToArray());
            }
            catch
            {
                AddUnavailable(results, target.Alias, target.Identity.EdidSerial, settings,
                    VcpOperationOutcome.Unreadable, UnreadableDetail);
                continue;
            }

            for (var index = 0; index < settings.Length; index++)
            {
                var (setting, definition) = settings[index];
                var reading = index < readings.Count ? readings[index] : default;
                if (!reading.Ok || reading.Code != definition.Code)
                {
                    results.Add(Result(target, setting, definition, VcpOperationOutcome.Unreadable,
                        UnreadableDetail));
                    continue;
                }
                if (reading.Current > reading.Maximum)
                {
                    results.Add(Result(target, setting, definition, VcpOperationOutcome.Unreadable,
                        InvalidBoundsDetail));
                    continue;
                }
                if (setting.Value > reading.Maximum)
                {
                    results.Add(Result(target, setting, definition, VcpOperationOutcome.OutOfRange,
                        $"Snapshot value {setting.Value} exceeds the monitor maximum {reading.Maximum}.",
                        reading.Current, reading.Maximum));
                    continue;
                }

                var changed = reading.Current != setting.Value;
                results.Add(Result(target, setting, definition,
                    changed ? VcpOperationOutcome.Applied : VcpOperationOutcome.AlreadyCorrect,
                    detail: null, reading.Current, reading.Maximum, changed));
            }
        }

        return results;
    }

    /// <summary>
    /// Produces an apply-only snapshot import plan without writing hardware or accessing
    /// configuration. The caller executes the returned plan after any command-level checks.
    /// </summary>
    public VcpWritePlan PlanImport(
        SettingsSnapshot snapshot,
        IReadOnlyList<SelectedMonitor> targets,
        IMonitorHardware hardware,
        bool includeInput)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(hardware);

        // The whole file, including entries outside the requested scope, must be safe before a
        // live read can reveal state or a later executor can receive a write.
        SettingsSnapshotValidator.Validate(snapshot);
        var targetsBySerial = TargetsBySerial(targets);
        RequireExactSerialScope(snapshot, targetsBySerial);

        var writes = new List<PlannedVcpWrite>();
        var preflight = new List<VcpOperationResult>();
        foreach (var snapshotMonitor in snapshot.Monitors)
        {
            var target = targetsBySerial[snapshotMonitor.EdidSerial];
            var settings = snapshotMonitor.Settings
                .Select(setting => (Setting: setting, Definition: VcpSettingCatalog.Require(setting.Name)))
                .ToArray();

            var eligible = new List<(SnapshotSetting Setting, VcpSettingDefinition Definition)>();
            foreach (var (setting, definition) in settings)
            {
                if (definition.ImportPolicy == SnapshotImportPolicy.ExplicitInputOptIn && !includeInput)
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.Excluded,
                        "Input-select is excluded unless --include-input is explicit."));
                    continue;
                }

                if (!CanWriteImport(definition, includeInput))
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.Unsupported,
                        $"Setting '{definition.Name}' is not enabled for snapshot import."));
                    continue;
                }

                eligible.Add((setting, definition));
            }

            if (eligible.Count == 0)
                continue;
            if (!target.Present)
            {
                AddImportUnavailable(preflight, target, eligible, VcpOperationOutcome.Absent, AbsentDetail);
                continue;
            }
            if (string.IsNullOrWhiteSpace(target.GdiName))
            {
                AddImportUnavailable(preflight, target, eligible, VcpOperationOutcome.Unsupported,
                    MissingReferenceDetail);
                continue;
            }

            IReadOnlyList<VcpReading> readings;
            try
            {
                readings = hardware.ReadMany(
                    new MonitorRef(target.GdiName),
                    eligible.Select(item => item.Definition.Code).ToArray());
            }
            catch
            {
                AddImportUnavailable(preflight, target, eligible, VcpOperationOutcome.Unreadable,
                    UnreadableDetail);
                continue;
            }

            for (var index = 0; index < eligible.Count; index++)
            {
                var (setting, definition) = eligible[index];
                var reading = index < readings.Count ? readings[index] : default;
                if (!reading.Ok || reading.Code != definition.Code)
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.Unreadable, UnreadableDetail));
                    continue;
                }
                if (reading.Current > reading.Maximum)
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.Unreadable, InvalidBoundsDetail,
                        reading.Current, reading.Maximum));
                    continue;
                }
                if (setting.Value > reading.Maximum)
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.OutOfRange,
                        $"Snapshot value {setting.Value} exceeds the monitor maximum {reading.Maximum}.",
                        reading.Current, reading.Maximum));
                    continue;
                }
                if (setting.Value == reading.Current)
                {
                    preflight.Add(ImportResult(target, definition, setting.Value,
                        VcpOperationOutcome.AlreadyCorrect,
                        "The snapshot value is already active.", reading.Current, reading.Maximum));
                    continue;
                }

                writes.Add(new PlannedVcpWrite(
                    target.Alias,
                    target.Identity,
                    target.GdiName,
                    definition.Name,
                    definition.Code,
                    setting.Value,
                    reading.Current,
                    VerificationPolicy.Managed)
                {
                    // Input remains outside the general writable catalog. Its explicit snapshot
                    // opt-in carries the measured static settle policy into generic execution.
                    StaticSettle = definition.Code == VcpCode.InputSelect
                        ? SettleProfile.For(VcpCode.InputSelect)
                        : null
                });
            }
        }

        return new VcpWritePlan("settings import", writes, preflight);
    }

    public static void SaveAtomically(SettingsSnapshot snapshot, string path)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(path))
            throw new ConfigException("A settings snapshot path is required.");

        SettingsSnapshotValidator.Validate(snapshot);
        string? tempPath = null;
        try
        {
            var targetPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(targetPath)
                            ?? throw new IOException($"Could not determine the directory for '{path}'.");
            Directory.CreateDirectory(directory);
            tempPath = Path.Combine(
                directory,
                $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

            var payload = JsonSerializer.SerializeToUtf8Bytes(
                snapshot,
                SettingsSnapshotJsonContext.Default.SettingsSnapshot);
            File.WriteAllBytes(tempPath, payload);
            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = null;
        }
        catch (Exception ex) when (ex is not ConfigException)
        {
            throw new ConfigException($"Could not write settings snapshot '{path}': {ex.Message}", ex);
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Preserve the original publication error. A later save uses a unique name.
                }
            }
        }
    }

    public static SettingsSnapshot Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ConfigException("A settings snapshot path is required.");

        try
        {
            var snapshot = JsonSerializer.Deserialize(
                File.ReadAllBytes(path),
                SettingsSnapshotJsonContext.Default.SettingsSnapshot)
                ?? throw new ConfigException("Settings snapshot document must not be null.");
            SettingsSnapshotValidator.Validate(snapshot);
            return snapshot;
        }
        catch (ConfigException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConfigException($"Could not load settings snapshot '{path}': {ex.Message}", ex);
        }
    }

    private static SnapshotMonitor ToSnapshotMonitor(InspectedMonitor inspection) => new()
    {
        Alias = inspection.Alias,
        EdidSerial = inspection.EdidSerial,
        Model = inspection.Model,
        Settings =
        [
            .. inspection.Settings
                .Where(reading => reading.Readable)
                .Select(reading => ToSnapshotSetting(reading))
        ]
    };

    private static SnapshotSetting ToSnapshotSetting(SettingReading reading)
    {
        var definition = VcpSettingCatalog.TryGet(reading.Code, out var found)
            ? found
            : throw new ConfigException($"Unknown snapshot VCP code '{reading.Code:X2}'.");
        return new SnapshotSetting
        {
            Name = definition.Name,
            Vcp = definition.Code.ToString("X2", CultureInfo.InvariantCulture),
            Value = reading.Value!.Value,
            Maximum = reading.Maximum!.Value,
            ImportPolicy = definition.ImportPolicy
        };
    }

    private static void AddUnavailable(
        ICollection<SettingsDiffResult> results,
        string alias,
        string serial,
        IReadOnlyList<(SnapshotSetting Setting, VcpSettingDefinition Definition)> settings,
        VcpOperationOutcome outcome,
        string detail)
    {
        foreach (var (setting, definition) in settings)
        {
            results.Add(new SettingsDiffResult(
                alias, serial, definition.Name, definition.Code,
                Current: null, setting.Value, Maximum: null,
                Changed: false, outcome, detail));
        }
    }

    private static SettingsDiffResult Result(
        SelectedMonitor monitor,
        SnapshotSetting setting,
        VcpSettingDefinition definition,
        VcpOperationOutcome outcome,
        string? detail,
        uint? current = null,
        uint? maximum = null,
        bool changed = false) => new(
            monitor.Alias,
            monitor.Identity.EdidSerial,
            definition.Name,
            definition.Code,
            current,
            setting.Value,
            maximum,
            changed,
            outcome,
            detail);

    private static Dictionary<string, SelectedMonitor> TargetsBySerial(
        IReadOnlyList<SelectedMonitor> targets)
    {
        var result = new Dictionary<string, SelectedMonitor>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Identity.EdidSerial) ||
                !result.TryAdd(target.Identity.EdidSerial, target))
            {
                throw new ConfigException(
                    "Selected monitors must have unique non-empty EDID serials for settings snapshot import.");
            }
        }

        return result;
    }

    private static void RequireExactSerialScope(
        SettingsSnapshot snapshot,
        IReadOnlyDictionary<string, SelectedMonitor> targetsBySerial)
    {
        if (snapshot.Monitors.Count != targetsBySerial.Count ||
            snapshot.Monitors.Any(monitor => !targetsBySerial.ContainsKey(monitor.EdidSerial)))
        {
            throw new ConfigException("Selected monitors do not exactly match the settings snapshot serial scope.");
        }
    }

    private static bool CanWriteImport(VcpSettingDefinition definition, bool includeInput)
        => definition.WriteEnabled ||
           (includeInput && definition.Code == VcpCode.InputSelect &&
            definition.ImportPolicy == SnapshotImportPolicy.ExplicitInputOptIn &&
            definition.SafetyClass == VcpSafetyClass.InputSelection);

    private static void AddImportUnavailable(
        ICollection<VcpOperationResult> results,
        SelectedMonitor monitor,
        IReadOnlyList<(SnapshotSetting Setting, VcpSettingDefinition Definition)> settings,
        VcpOperationOutcome outcome,
        string detail)
    {
        foreach (var (setting, definition) in settings)
            results.Add(ImportResult(monitor, definition, setting.Value, outcome, detail));
    }

    private static VcpOperationResult ImportResult(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        uint target,
        VcpOperationOutcome outcome,
        string detail,
        uint? before = null,
        uint? maximum = null) => new(
            monitor.Alias,
            monitor.Identity.EdidSerial,
            setting.Name,
            setting.Code,
            before,
            target,
            maximum,
            outcome,
            detail);
}
