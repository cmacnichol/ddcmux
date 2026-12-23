namespace DdcMux.Core;

public sealed record CapturedSetting(
    string Alias,
    string EdidSerial,
    string Setting,
    byte Code,
    bool Readable,
    uint? Value,
    uint? Maximum,
    string? Detail);

public sealed record SettingsCapture(
    string Profile,
    IReadOnlyList<CapturedSetting> Results)
{
    public bool Complete => Results.Count > 0 && Results.All(result => result.Readable);
}

public sealed class SettingsProfileService
{
    private const string AbsentDetail = "Monitor is not connected or is powered off.";
    private const string MissingReferenceDetail = "Monitor has no active display reference.";
    private const string UnreadableDetail = "The monitor did not answer this setting read.";
    private const string InvalidBoundsDetail = "The monitor reported a current value above its maximum.";

    public IReadOnlyList<SettingsProfileConfig> List(DdcMuxConfig config)
    {
        SettingsConfigValidator.Validate(config);
        return config.SettingsProfiles
            .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public SettingsCapture Capture(
        IMonitorHardware hardware,
        IReadOnlyList<SelectedMonitor> monitors,
        IReadOnlyList<VcpSettingDefinition> settings,
        string profile)
    {
        if (string.IsNullOrWhiteSpace(profile))
            throw new ConfigException("A settings profile name is required.");
        if (monitors.Count == 0)
            throw new ConfigException("Capture requires at least one monitor.");

        var approved = ApproveSettings(settings);
        var results = new List<CapturedSetting>(monitors.Count * approved.Count);
        foreach (var monitor in monitors)
        {
            if (!monitor.Present)
            {
                AddUnavailable(results, monitor, approved, AbsentDetail);
                continue;
            }

            if (string.IsNullOrWhiteSpace(monitor.GdiName))
            {
                AddUnavailable(results, monitor, approved, MissingReferenceDetail);
                continue;
            }

            var readings = hardware.ReadMany(
                new MonitorRef(monitor.GdiName),
                approved.Select(setting => setting.Code).ToArray());
            for (var index = 0; index < approved.Count; index++)
            {
                var setting = approved[index];
                var reading = index < readings.Count ? readings[index] : default;
                var valid = reading.Ok && reading.Current <= reading.Maximum;
                results.Add(valid
                    ? new CapturedSetting(
                        monitor.Alias, monitor.Identity.EdidSerial, setting.Name, setting.Code,
                        Readable: true, reading.Current, reading.Maximum, Detail: null)
                    : new CapturedSetting(
                        monitor.Alias, monitor.Identity.EdidSerial, setting.Name, setting.Code,
                        Readable: false, Value: null, Maximum: null,
                        reading.Ok ? InvalidBoundsDetail : UnreadableDetail));
            }
        }

        return new SettingsCapture(profile, results);
    }

    public DdcMuxConfig MergeCapture(DdcMuxConfig latest, SettingsCapture capture)
    {
        SettingsConfigValidator.Validate(latest);
        var captured = ValidateCaptureForMerge(latest, capture);
        var merged = Clone(latest);
        var profile = merged.SettingsProfiles.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, capture.Profile, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            profile = new SettingsProfileConfig { Name = capture.Profile };
            merged.SettingsProfiles.Add(profile);
        }

        foreach (var item in captured)
        {
            var monitor = profile.Monitors.FirstOrDefault(candidate =>
                string.Equals(candidate.EdidSerial, item.Serial, StringComparison.OrdinalIgnoreCase));
            if (monitor is null)
            {
                monitor = new MonitorSettingsConfig { EdidSerial = item.Serial };
                profile.Monitors.Add(monitor);
            }

            var setting = monitor.Settings.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, item.Definition.Name, StringComparison.OrdinalIgnoreCase));
            if (setting is null)
            {
                monitor.Settings.Add(new SettingValueConfig
                {
                    Name = item.Definition.Name,
                    Value = item.Result.Value!.Value
                });
            }
            else
            {
                setting.Name = item.Definition.Name;
                setting.Value = item.Result.Value!.Value;
            }
        }

        SettingsConfigValidator.Validate(merged);
        return merged;
    }

    public VcpWritePlan PlanApply(
        DdcMuxConfig config,
        string profile,
        string? monitorAlias,
        bool all,
        IMonitorHardware hardware)
    {
        SettingsConfigValidator.Validate(config);
        var storedProfile = config.SettingsProfiles.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, profile, StringComparison.OrdinalIgnoreCase));
        if (storedProfile is null)
            throw new ConfigException($"Unknown settings profile '{profile}'.");

        var hasAlias = !string.IsNullOrWhiteSpace(monitorAlias);
        if (hasAlias == all)
            throw new ConfigException("Specify exactly one configured monitor alias or use --all.");

        if (hasAlias)
        {
            var configured = config.FindByAlias(monitorAlias!);
            if (configured is null)
                throw new ConfigException($"Unknown configured monitor alias '{monitorAlias}'.");
            if (!storedProfile.Monitors.Any(monitor => string.Equals(
                    monitor.EdidSerial, configured.EdidSerial, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ConfigException(
                    $"Settings profile '{storedProfile.Name}' has no entry for monitor alias '{configured.Alias}'.");
            }
        }

        var selected = new ConfiguredMonitorSelector(hardware).Select(
            config, monitorAlias, all);
        if (all)
        {
            selected = selected.Where(monitor => storedProfile.Monitors.Any(stored =>
                string.Equals(
                    stored.EdidSerial,
                    monitor.Identity.EdidSerial,
                    StringComparison.OrdinalIgnoreCase))).ToArray();
        }

        var writes = new List<PlannedVcpWrite>();
        var preflight = new List<VcpOperationResult>();
        foreach (var monitor in selected)
        {
            var storedMonitor = storedProfile.Monitors.Single(stored => string.Equals(
                stored.EdidSerial,
                monitor.Identity.EdidSerial,
                StringComparison.OrdinalIgnoreCase));
            var definitions = storedMonitor.Settings
                .Select(setting => VcpSettingCatalog.Require(setting.Name))
                .ToArray();

            if (!monitor.Present)
            {
                AddApplyUnavailable(preflight, monitor, storedMonitor, definitions,
                    VcpOperationOutcome.Absent, AbsentDetail);
                continue;
            }
            if (string.IsNullOrWhiteSpace(monitor.GdiName))
            {
                AddApplyUnavailable(preflight, monitor, storedMonitor, definitions,
                    VcpOperationOutcome.Unsupported, MissingReferenceDetail);
                continue;
            }

            var readings = hardware.ReadMany(
                new MonitorRef(monitor.GdiName),
                definitions.Select(definition => definition.Code).ToArray());
            for (var index = 0; index < definitions.Length; index++)
            {
                var definition = definitions[index];
                var target = storedMonitor.Settings[index].Value;
                var reading = index < readings.Count ? readings[index] : default;
                if (!reading.Ok || reading.Code != definition.Code)
                {
                    preflight.Add(ApplyResult(
                        monitor, definition, VcpOperationOutcome.Unreadable,
                        UnreadableDetail, target: target));
                    continue;
                }
                if (reading.Current > reading.Maximum)
                {
                    preflight.Add(ApplyResult(
                        monitor, definition, VcpOperationOutcome.Unreadable,
                        InvalidBoundsDetail, reading.Current, target, reading.Maximum));
                    continue;
                }
                if (target > reading.Maximum)
                {
                    preflight.Add(ApplyResult(
                        monitor, definition, VcpOperationOutcome.OutOfRange,
                        $"Profile value {target} exceeds the monitor maximum {reading.Maximum}.",
                        reading.Current, target, reading.Maximum));
                    continue;
                }
                if (target == reading.Current)
                {
                    preflight.Add(ApplyResult(
                        monitor, definition, VcpOperationOutcome.AlreadyCorrect,
                        "The profile value is already active.",
                        reading.Current, target, reading.Maximum));
                    continue;
                }

                writes.Add(new PlannedVcpWrite(
                    monitor.Alias,
                    monitor.Identity,
                    monitor.GdiName,
                    definition.Name,
                    definition.Code,
                    target,
                    reading.Current,
                    VerificationPolicy.Managed));
            }
        }

        return new VcpWritePlan($"settings apply {storedProfile.Name}", writes, preflight);
    }

    public bool Delete(DdcMuxConfig config, string profile)
    {
        SettingsConfigValidator.Validate(config);
        var index = config.SettingsProfiles.FindIndex(candidate =>
            string.Equals(candidate.Name, profile, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            throw new ConfigException($"Unknown settings profile '{profile}'.");

        config.SettingsProfiles.RemoveAt(index);
        return true;
    }

    private static void AddApplyUnavailable(
        ICollection<VcpOperationResult> results,
        SelectedMonitor monitor,
        MonitorSettingsConfig stored,
        IReadOnlyList<VcpSettingDefinition> definitions,
        VcpOperationOutcome outcome,
        string detail)
    {
        for (var index = 0; index < definitions.Count; index++)
        {
            results.Add(ApplyResult(
                monitor,
                definitions[index],
                outcome,
                detail,
                target: stored.Settings[index].Value));
        }
    }

    private static VcpOperationResult ApplyResult(
        SelectedMonitor monitor,
        VcpSettingDefinition setting,
        VcpOperationOutcome outcome,
        string detail,
        uint? before = null,
        uint? target = null,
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

    private static IReadOnlyList<(CapturedSetting Result, string Serial, VcpSettingDefinition Definition)>
        ValidateCaptureForMerge(DdcMuxConfig latest, SettingsCapture capture)
    {
        if (capture is null || string.IsNullOrWhiteSpace(capture.Profile))
            throw new ConfigException("A settings profile name is required.");
        if (capture.Results is null || capture.Results.Count == 0 || !capture.Complete)
            throw new ConfigException("An incomplete settings capture cannot be merged.");

        var seen = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var validated = new List<(CapturedSetting, string, VcpSettingDefinition)>(capture.Results.Count);
        foreach (var result in capture.Results)
        {
            if (result is null || !result.Readable || result.Value is null || result.Maximum is null ||
                result.Value > result.Maximum)
            {
                throw new ConfigException("An incomplete settings capture cannot be merged.");
            }

            var configured = latest.FindBySerial(result.EdidSerial);
            if (configured is null)
            {
                throw new ConfigException(
                    $"Captured monitor serial '{result.EdidSerial}' is no longer configured.");
            }

            if (!VcpSettingCatalog.TryGet(result.Setting, out var definition) ||
                !string.Equals(result.Setting, definition.Name, StringComparison.Ordinal) ||
                result.Code != definition.Code ||
                !definition.WriteEnabled ||
                !definition.AllowedOperations.Contains(ManagedVcpOperation.Profile) ||
                definition.Settle is null ||
                definition.SafetyClass is not VcpSafetyClass.UserSetting)
            {
                throw new ConfigException(
                    $"Captured setting '{result.Setting}' is not enabled for settings profiles.");
            }

            if (!seen.TryGetValue(configured.EdidSerial, out var settingNames))
            {
                settingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                seen[configured.EdidSerial] = settingNames;
            }
            if (!settingNames.Add(definition.Name))
            {
                throw new ConfigException(
                    $"Captured setting '{definition.Name}' appears more than once for monitor '{configured.EdidSerial}'.");
            }

            validated.Add((result, configured.EdidSerial, definition));
        }

        return validated;
    }

    private static IReadOnlyList<VcpSettingDefinition> ApproveSettings(
        IReadOnlyList<VcpSettingDefinition> settings)
    {
        if (settings.Count == 0)
            throw new ConfigException("Capture requires at least one setting.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var requested in settings)
        {
            if (requested is null ||
                !VcpSettingCatalog.TryGet(requested.Name, out var approved) ||
                !ReferenceEquals(requested, approved) ||
                !approved.WriteEnabled ||
                !approved.AllowedOperations.Contains(ManagedVcpOperation.Profile) ||
                approved.Settle is null ||
                approved.SafetyClass is not VcpSafetyClass.UserSetting)
            {
                throw new ConfigException(
                    $"Setting '{requested?.Name ?? "<null>"}' is not enabled for settings profiles.");
            }

            if (!names.Add(approved.Name))
                throw new ConfigException($"Capture setting '{approved.Name}' was specified more than once.");
        }

        return settings;
    }

    private static void AddUnavailable(
        ICollection<CapturedSetting> results,
        SelectedMonitor monitor,
        IReadOnlyList<VcpSettingDefinition> settings,
        string detail)
    {
        foreach (var setting in settings)
        {
            results.Add(new CapturedSetting(
                monitor.Alias,
                monitor.Identity.EdidSerial,
                setting.Name,
                setting.Code,
                Readable: false,
                Value: null,
                Maximum: null,
                detail));
        }
    }

    private static DdcMuxConfig Clone(DdcMuxConfig config) => new()
    {
        SchemaVersion = config.SchemaVersion,
        Sources = [.. config.Sources],
        DesiredSource = config.DesiredSource,
        Monitors =
        [
            .. config.Monitors.Select(monitor => new MonitorConfig
            {
                Alias = monitor.Alias,
                EdidSerial = monitor.EdidSerial,
                Model = monitor.Model,
                Uid = monitor.Uid,
                Inputs =
                [
                    .. monitor.Inputs.Select(input => new InputMapping
                    {
                        Value = input.Value,
                        Label = input.Label
                    })
                ]
            })
        ],
        SettingsProfiles =
        [
            .. config.SettingsProfiles.Select(profile => new SettingsProfileConfig
            {
                Name = profile.Name,
                Monitors =
                [
                    .. profile.Monitors.Select(monitor => new MonitorSettingsConfig
                    {
                        EdidSerial = monitor.EdidSerial,
                        Settings =
                        [
                            .. monitor.Settings.Select(setting => new SettingValueConfig
                            {
                                Name = setting.Name,
                                Value = setting.Value
                            })
                        ]
                    })
                ]
            })
        ]
    };
}
