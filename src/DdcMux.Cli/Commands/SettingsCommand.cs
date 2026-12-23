using System.Globalization;
using DdcMux.Core;

namespace DdcMux.Cli;

internal static class SettingsCommand
{
    private const string Usage = """
        Usage:
          ddcmux settings inspect <monitor|--all>
          ddcmux settings adjust <monitor|--all> <setting> <delta>
          ddcmux settings cycle <monitor|--all> <setting> <value> <value> [value...]
          ddcmux settings profiles
          ddcmux settings capture <profile> <monitor|--all> <setting> [setting...]
          ddcmux settings apply <profile> <monitor|--all>
          ddcmux settings delete <profile>
          ddcmux settings export <monitor|--all> <path>
          ddcmux settings diff <monitor|--all> <path>
          ddcmux settings import <monitor|--all> <path> [--include-input]
        """;

    public static int Run(ParsedArgs args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, CommandContext.Create, null, SettingsCommandRuntime.Default);

    internal static int Run(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        Func<CommandContext> createContext,
        string? failureLogPath = null) =>
        Run(args, stdout, stderr, createContext, failureLogPath, SettingsCommandRuntime.Default);

    internal static int Run(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        Func<CommandContext> createContext,
        string? failureLogPath,
        SettingsCommandRuntime runtime)
    {
        if (!TryParse(args, out var request, out var error))
            return WriteError(args, stdout, stderr, error!, ExitCode.ConfigError);

        try
        {
            var context = createContext();
            var service = new SettingsProfileService();

            if (request!.Operation == SettingsOperation.Profiles)
            {
                IReadOnlyList<SettingsProfileConfig> profiles;
                using (runtime.EnterConfig(context.ConfigPath))
                    profiles = service.List(runtime.LoadFullWhileLocked(context.ConfigPath));
                WriteProfiles(args, stdout, profiles);
                return (int)ExitCode.Ok;
            }

            if (request.Operation == SettingsOperation.Delete)
                return DeleteProfile(args, stdout, context, request, service, runtime);

            if (request.Operation == SettingsOperation.Capture)
                return CaptureProfile(args, stdout, context, request, service, runtime);

            if (request.Operation is SettingsOperation.Export or SettingsOperation.Diff or SettingsOperation.Import)
                return RunSnapshot(args, stdout, context, request, runtime, failureLogPath);

            IReadOnlyList<InspectedMonitor>? inspected = null;
            VcpOperationReport? report = null;
            string? applyProfile = null;
            var noHardware = false;
            using (runtime.EnterHardware())
            {
                if (request.Operation == SettingsOperation.Apply)
                {
                    var latest = runtime.LoadFullDuringHardware(context.ConfigPath);
                    var plan = service.PlanApply(
                        latest, request.Profile!, request.Alias, request.All, context.Hardware);
                    applyProfile = service.List(latest).Single(profile =>
                        string.Equals(profile.Name, request.Profile, StringComparison.OrdinalIgnoreCase)).Name;
                    report = new VcpExecutor(context.Hardware)
                        .Execute(plan, new VcpExecutionOptions(Verify: args.ShouldVerify));
                }
                else
                {
                    var targets = new ConfiguredMonitorSelector(context.Hardware)
                        .Select(context.Config, request.Alias, request.All);
                    if (!targets.Any(target => target.Present))
                    {
                        noHardware = true;
                    }
                    else if (request.Operation == SettingsOperation.Inspect)
                    {
                        inspected = new SettingsInspector(context.Hardware)
                            .Inspect(targets, VcpSettingCatalog.All);
                    }
                    else
                    {
                        var planner = new SettingsAdjustmentPlanner(context.Hardware);
                        var mutationPlan = request.Operation == SettingsOperation.Adjust
                            ? planner.PlanAdjustment(targets, request.Setting!, request.Delta)
                            : planner.PlanCycle(targets, request.Setting!, request.Values!);
                        report = new VcpExecutor(context.Hardware)
                            .Execute(mutationPlan, new VcpExecutionOptions(Verify: args.ShouldVerify));
                    }
                }
            }

            if (noHardware)
                return WriteError(
                    args, stdout, stderr, "No target monitors detected.", ExitCode.NoHardware);

            if (inspected is not null)
            {
                WriteInspection(args, stdout, inspected);
                return inspected.Any(monitor => monitor.Settings.Any(setting => !setting.Readable))
                    ? (int)ExitCode.Partial
                    : (int)ExitCode.Ok;
            }

            FailureLog.Record(report!, failureLogPath ?? FailureLog.DefaultPath);
            if (request.Operation == SettingsOperation.Apply)
                WriteApply(args, stdout, applyProfile!, report!);
            else
                WriteMutation(args, stdout, request.Operation, report!);
            return (int)Reporter.ExitCodeFor(report!);
        }
        catch (HardwareUnavailableException)
        {
            return WriteError(
                args,
                stdout,
                stderr,
                "Another ddcmux instance is using the monitors. Try again in a moment.",
                ExitCode.Partial);
        }
        catch (ConfigException exception)
        {
            return WriteError(args, stdout, stderr, exception.Message, ExitCode.ConfigError);
        }
    }

    private static bool TryParse(
        ParsedArgs args,
        out SettingsRequest? request,
        out string? error)
    {
        request = null;
        error = null;

        if (args.Verify && args.NoVerify)
        {
            error = "--verify and --no-verify cannot be combined.";
            return false;
        }

        if (args.Operands.Length == 0)
            return UsageError(out error);

        var operation = args.Operands[0].ToLowerInvariant() switch
        {
            "inspect" => SettingsOperation.Inspect,
            "adjust" => SettingsOperation.Adjust,
            "cycle" => SettingsOperation.Cycle,
            "profiles" => SettingsOperation.Profiles,
            "capture" => SettingsOperation.Capture,
            "apply" => SettingsOperation.Apply,
            "delete" => SettingsOperation.Delete,
            "export" => SettingsOperation.Export,
            "diff" => SettingsOperation.Diff,
            "import" => SettingsOperation.Import,
            _ => SettingsOperation.Unknown
        };

        if (operation == SettingsOperation.Unknown)
            return UsageError(out error);

        if (args.IncludeInput && operation != SettingsOperation.Import)
        {
            error = "--include-input is only accepted by settings import.";
            return false;
        }

        if ((operation is SettingsOperation.Profiles or SettingsOperation.Capture or
            SettingsOperation.Delete) && (args.Verify || args.NoVerify))
        {
            error = $"Settings profile {args.Operands[0]} does not accept --verify or --no-verify.";
            return false;
        }

        if (operation is SettingsOperation.Export or SettingsOperation.Diff)
        {
            if (args.Verify || args.NoVerify)
            {
                error = $"Settings snapshot {args.Operands[0]} does not accept --verify or --no-verify.";
                return false;
            }
            if (args.IncludeInput || (args.All ? args.Operands.Length != 2 : args.Operands.Length != 3))
                return UsageError(out error);
            request = new SettingsRequest(
                operation, args.All ? null : args.Operands[1], args.All, null, 0, null, null, null,
                args.Operands[args.All ? 1 : 2]);
            return true;
        }

        if (operation == SettingsOperation.Import)
        {
            if (args.All ? args.Operands.Length != 2 : args.Operands.Length != 3)
                return UsageError(out error);
            request = new SettingsRequest(
                operation, args.All ? null : args.Operands[1], args.All, null, 0, null, null, null,
                args.Operands[args.All ? 1 : 2]);
            return true;
        }

        if (operation == SettingsOperation.Profiles)
        {
            if (args.All || args.Operands.Length != 1)
                return UsageError(out error);

            request = new SettingsRequest(operation, null, false, null, 0, null, null, null);
            return true;
        }

        if (operation == SettingsOperation.Delete)
        {
            if (args.All || args.Operands.Length != 2)
                return UsageError(out error);

            request = new SettingsRequest(
                operation, null, false, null, 0, null, args.Operands[1], null);
            return true;
        }

        if (operation == SettingsOperation.Apply)
        {
            if (args.All ? args.Operands.Length != 2 : args.Operands.Length != 3)
                return UsageError(out error);

            request = new SettingsRequest(
                operation,
                args.All ? null : args.Operands[2],
                args.All,
                null,
                0,
                null,
                args.Operands[1],
                null);
            return true;
        }

        if (operation == SettingsOperation.Capture)
        {
            var firstSetting = args.All ? 2 : 3;
            if (args.Operands.Length <= firstSetting)
                return UsageError(out error);

            var settings = new List<VcpSettingDefinition>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in args.Operands[firstSetting..])
            {
                var profileSetting = RequireProfileSetting(name, out error);
                if (profileSetting is null)
                {
                    if (args.All && settings.Count == 0 && args.Operands.Length > firstSetting + 1)
                        return UsageError(out error);
                    return false;
                }
                if (!names.Add(profileSetting.Name))
                {
                    error = $"Capture setting '{profileSetting.Name}' was specified more than once.";
                    return false;
                }
                settings.Add(profileSetting);
            }

            request = new SettingsRequest(
                operation,
                args.All ? null : args.Operands[2],
                args.All,
                null,
                0,
                null,
                args.Operands[1],
                settings);
            return true;
        }

        if (operation == SettingsOperation.Inspect)
        {
            if (args.Verify || args.NoVerify)
            {
                error = "Settings inspection does not accept --verify or --no-verify.";
                return false;
            }

            if (args.All ? args.Operands.Length != 1 : args.Operands.Length != 2)
                return UsageError(out error);

            request = new SettingsRequest(
                operation,
                args.All ? null : args.Operands[1],
                args.All,
                Setting: null,
                Delta: 0,
                Values: null,
                Profile: null,
                Settings: null);
            return true;
        }

        var settingIndex = args.All ? 1 : 2;
        var minimumOperands = operation == SettingsOperation.Adjust
            ? (args.All ? 3 : 4)
            : (args.All ? 4 : 5);
        if (args.Operands.Length != minimumOperands && operation == SettingsOperation.Adjust)
            return UsageError(out error);
        if (args.Operands.Length < minimumOperands && operation == SettingsOperation.Cycle)
            return UsageError(out error);

        var alias = args.All ? null : args.Operands[1];
        var setting = RequireWritableSetting(args.Operands[settingIndex], operation, out error);
        if (setting is null) return false;

        if (operation == SettingsOperation.Adjust)
        {
            if (!long.TryParse(
                    args.Operands[settingIndex + 1],
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out var delta))
            {
                error = $"'{args.Operands[settingIndex + 1]}' is not a signed base-10 integer.";
                return false;
            }

            request = new SettingsRequest(
                operation, alias, args.All, setting, delta, Values: null, Profile: null, Settings: null);
            return true;
        }

        var valueTexts = args.Operands[(settingIndex + 1)..];
        var values = new uint[valueTexts.Length];
        for (var index = 0; index < valueTexts.Length; index++)
        {
            if (!uint.TryParse(
                    valueTexts[index],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out values[index]))
            {
                error = $"'{valueTexts[index]}' is not an unsigned base-10 integer.";
                return false;
            }
        }

        if (values.Distinct().Count() != values.Length)
        {
            error = "Settings cycle values must be unique.";
            return false;
        }

        request = new SettingsRequest(
            operation, alias, args.All, setting, Delta: 0, values, Profile: null, Settings: null);
        return true;
    }

    private static VcpSettingDefinition? RequireProfileSetting(string name, out string? error)
    {
        VcpSettingDefinition setting;
        try
        {
            setting = VcpSettingCatalog.Require(name);
        }
        catch (ConfigException exception)
        {
            error = exception.Message;
            return null;
        }

        if (!setting.WriteEnabled ||
            !setting.AllowedOperations.Contains(ManagedVcpOperation.Profile) ||
            setting.Settle is null ||
            setting.SafetyClass is not VcpSafetyClass.UserSetting)
        {
            error = $"Setting '{setting.Name}' is not enabled for settings profiles.";
            return null;
        }

        error = null;
        return setting;
    }

    private static VcpSettingDefinition? RequireWritableSetting(
        string name,
        SettingsOperation operation,
        out string? error)
    {
        VcpSettingDefinition setting;
        try
        {
            setting = VcpSettingCatalog.Require(name);
        }
        catch (ConfigException exception)
        {
            error = exception.Message;
            return null;
        }

        var managedOperation = operation == SettingsOperation.Adjust
            ? ManagedVcpOperation.Adjust
            : ManagedVcpOperation.Cycle;
        if (!setting.WriteEnabled ||
            !setting.AllowedOperations.Contains(managedOperation) ||
            setting.Settle is null)
        {
            var operationName = operation == SettingsOperation.Adjust
                ? "adjustment"
                : "cycling";
            error = $"Setting '{setting.Name}' is not enabled for managed {operationName}.";
            return null;
        }

        error = null;
        return setting;
    }

    private static bool UsageError(out string? error)
    {
        error = Usage;
        return false;
    }

    private static int WriteError(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        string message,
        ExitCode exitCode)
    {
        stderr.WriteLine($"error: {message}");
        if (args.Json)
            JsonReporter.WriteError(new JsonErrorResponse(message, (int)exitCode), stdout);
        return (int)exitCode;
    }

    private static void WriteInspection(
        ParsedArgs args,
        TextWriter stdout,
        IReadOnlyList<InspectedMonitor> inspected)
    {
        if (!args.Json)
        {
            Reporter.WriteSettingsInspect(stdout, inspected);
            return;
        }

        JsonReporter.WriteSettingsInspect(
            new JsonSettingsInspectResponse(inspected.Select(monitor =>
                new JsonSettingsMonitor(
                    monitor.Alias,
                    monitor.EdidSerial,
                    monitor.Model,
                    monitor.Settings.Select(setting => new JsonSettingReading(
                        setting.Name,
                        VcpCode.Format(setting.Code),
                        setting.Readable,
                        setting.Value,
                        setting.Maximum,
                        setting.WriteEnabled,
                        setting.Detail)).ToArray())).ToArray()),
            stdout);
    }

    private static int DeleteProfile(
        ParsedArgs args,
        TextWriter stdout,
        CommandContext context,
        SettingsRequest request,
        SettingsProfileService service,
        SettingsCommandRuntime runtime)
    {
        string storedName;
        using (runtime.EnterConfig(context.ConfigPath))
        {
            var latest = runtime.LoadFullWhileLocked(context.ConfigPath);
            var stored = service.List(latest).FirstOrDefault(profile =>
                string.Equals(profile.Name, request.Profile, StringComparison.OrdinalIgnoreCase));
            service.Delete(latest, request.Profile!);
            storedName = stored!.Name;
            runtime.SaveWhileLocked(latest, context.ConfigPath);
        }

        if (args.Json)
            JsonReporter.WriteSettingsDelete(new JsonSettingsDeleteResponse(storedName, true), stdout);
        else
            stdout.WriteLine($"Deleted settings profile '{storedName}'.");
        return (int)ExitCode.Ok;
    }

    private static int CaptureProfile(
        ParsedArgs args,
        TextWriter stdout,
        CommandContext context,
        SettingsRequest request,
        SettingsProfileService service,
        SettingsCommandRuntime runtime)
    {
        SettingsCapture capture;
        using (runtime.EnterHardware())
        {
            var targets = new ConfiguredMonitorSelector(context.Hardware)
                .Select(context.Config, request.Alias, request.All);
            capture = service.Capture(
                context.Hardware, targets, request.Settings!, request.Profile!);
        }

        var saved = false;
        if (capture.Complete)
        {
            using (runtime.EnterConfig(context.ConfigPath))
            {
                var latest = runtime.LoadFullWhileLocked(context.ConfigPath);
                var merged = service.MergeCapture(latest, capture);
                runtime.SaveWhileLocked(merged, context.ConfigPath);
                saved = true;
            }
        }

        WriteCapture(args, stdout, capture, saved);
        return saved ? (int)ExitCode.Ok : (int)ExitCode.Partial;
    }

    private static int RunSnapshot(
        ParsedArgs args,
        TextWriter stdout,
        CommandContext context,
        SettingsRequest request,
        SettingsCommandRuntime runtime,
        string? failureLogPath)
    {
        var snapshots = new SettingsSnapshotService();
        if (request.Operation == SettingsOperation.Export)
        {
            SnapshotExport export;
            using (runtime.EnterHardware())
            {
                var targets = new ConfiguredMonitorSelector(context.Hardware)
                    .Select(context.Config, request.Alias, request.All);
                export = snapshots.Export(targets, context.Hardware, DateTimeOffset.UtcNow);
            }

            SettingsSnapshotService.SaveAtomically(export.Snapshot, request.Path!);
            WriteSnapshotExport(args, stdout, Path.GetFullPath(request.Path!), export);
            return (int)ExitCode.Ok;
        }

        // Loading validates the complete document before the hardware phase; it never touches config.
        var snapshot = SettingsSnapshotService.Load(request.Path!);
        IReadOnlyList<SettingsDiffResult>? diff = null;
        VcpOperationReport? import = null;
        using (runtime.EnterHardware())
        {
            var targets = new ConfiguredMonitorSelector(context.Hardware)
                .Select(context.Config, request.Alias, request.All);
            if (request.Operation == SettingsOperation.Diff)
            {
                diff = snapshots.Diff(snapshot, targets, context.Hardware);
            }
            else
            {
                var plan = snapshots.PlanImport(snapshot, targets, context.Hardware, args.IncludeInput);
                import = new VcpExecutor(context.Hardware)
                    .Execute(plan, new VcpExecutionOptions(Verify: args.ShouldVerify));
            }
        }

        if (diff is not null)
        {
            WriteSnapshotDiff(args, stdout, diff);
            return SnapshotDiffExitCode(diff);
        }

        FailureLog.Record(import!, failureLogPath ?? FailureLog.DefaultPath);
        WriteSnapshotImport(args, stdout, Path.GetFullPath(request.Path!), args.IncludeInput, import!);
        return (int)Reporter.ExitCodeFor(import!);
    }

    private static void WriteSnapshotExport(
        ParsedArgs args,
        TextWriter stdout,
        string path,
        SnapshotExport export)
    {
        var monitors = export.Inspection.Select(monitor => new JsonSettingsMonitor(
            monitor.Alias, monitor.EdidSerial, monitor.Model,
            monitor.Settings.Select(setting => new JsonSettingReading(
                setting.Name, VcpCode.Format(setting.Code), setting.Readable, setting.Value,
                setting.Maximum, setting.WriteEnabled, setting.Detail)).ToArray())).ToArray();
        var settingCount = export.Snapshot.Monitors.Sum(monitor => monitor.Settings.Count);
        if (args.Json)
        {
            JsonReporter.WriteSettingsExport(new JsonSettingsExportResponse(
                path, export.Snapshot.SchemaVersion, export.Snapshot.Monitors.Count, settingCount, monitors), stdout);
            return;
        }

        stdout.WriteLine($"Saved settings snapshot to '{path}'.");
        Reporter.WriteSettingsInspect(stdout, export.Inspection);
    }

    private static void WriteSnapshotDiff(
        ParsedArgs args,
        TextWriter stdout,
        IReadOnlyList<SettingsDiffResult> results)
    {
        var anyChanged = results.Any(result => result.Changed);
        var anyFailed = results.Any(result => result.Outcome is not VcpOperationOutcome.Applied and
            not VcpOperationOutcome.AlreadyCorrect and not VcpOperationOutcome.Excluded);
        if (args.Json)
        {
            JsonReporter.WriteSettingsDiff(new JsonSettingsDiffResponse(anyChanged, anyFailed,
                results.Select(result => new JsonSettingsDiffRow(
                    result.Alias, result.EdidSerial, result.Setting, VcpCode.Format(result.Code),
                    result.Current, result.Target, result.Maximum, result.Changed,
                    result.Outcome.ToString(), result.Detail)).ToArray()), stdout);
            return;
        }

        stdout.WriteLine("Monitor\tSetting\tCurrent\tTarget\tMaximum\tOutcome\tDetail");
        foreach (var result in results)
            stdout.WriteLine($"{result.Alias}\t{result.Setting}\t{result.Current?.ToString() ?? "-"}\t{result.Target}\t{result.Maximum?.ToString() ?? "-"}\t{result.Outcome}\t{result.Detail ?? "-"}");
    }

    private static int SnapshotDiffExitCode(IReadOnlyList<SettingsDiffResult> results) =>
        results.Any(result => result.Outcome is not VcpOperationOutcome.Applied and
            not VcpOperationOutcome.AlreadyCorrect and not VcpOperationOutcome.Excluded)
            ? (int)ExitCode.Partial
            : (int)ExitCode.Ok;

    private static void WriteSnapshotImport(
        ParsedArgs args,
        TextWriter stdout,
        string path,
        bool includedInput,
        VcpOperationReport report)
    {
        if (!args.Json)
        {
            Reporter.WriteSettingsOperation(stdout, report);
            return;
        }

        JsonReporter.WriteSettingsImport(new JsonSettingsImportResponse(
            path, includedInput, report.AnyFailed, OperationRows(report)), stdout);
    }

    private static void WriteProfiles(
        ParsedArgs args,
        TextWriter stdout,
        IReadOnlyList<SettingsProfileConfig> profiles)
    {
        var rows = profiles.Select(profile => new JsonSettingsProfileRow(
            profile.Name,
            profile.Monitors.Count,
            profile.Monitors.Sum(monitor => monitor.Settings.Count))).ToArray();

        if (args.Json)
        {
            JsonReporter.WriteSettingsProfiles(new JsonSettingsProfilesResponse(rows), stdout);
            return;
        }

        stdout.WriteLine("Name\tMonitors\tSettings");
        foreach (var row in rows)
            stdout.WriteLine($"{row.Name}\t{row.MonitorCount}\t{row.SettingCount}");
    }

    private static void WriteCapture(
        ParsedArgs args,
        TextWriter stdout,
        SettingsCapture capture,
        bool saved)
    {
        var rows = capture.Results.Select(result => new JsonCapturedSettingRow(
            result.Alias,
            result.EdidSerial,
            result.Setting,
            VcpCode.Format(result.Code),
            result.Readable,
            result.Value,
            result.Maximum,
            result.Detail)).ToArray();
        var monitorsUpdated = saved
            ? capture.Results.Select(result => result.EdidSerial)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count()
            : 0;
        var settingsCaptured = saved ? capture.Results.Count : 0;

        if (args.Json)
        {
            JsonReporter.WriteSettingsCapture(
                new JsonSettingsCaptureResponse(
                    capture.Profile, saved, monitorsUpdated, settingsCaptured, rows),
                stdout);
            return;
        }

        stdout.WriteLine("Monitor\tSetting\tValue\tMaximum\tResult");
        foreach (var row in rows)
        {
            stdout.WriteLine(
                $"{row.Alias}\t{row.Setting}\t{row.Value?.ToString() ?? "-"}\t" +
                $"{row.Maximum?.ToString() ?? "-"}\t{(row.Readable ? "captured" : row.Detail)}");
        }
        stdout.WriteLine(saved
            ? $"Saved settings profile '{capture.Profile}'."
            : $"Settings profile '{capture.Profile}' was not saved because the capture was incomplete.");
    }

    private static void WriteApply(
        ParsedArgs args,
        TextWriter stdout,
        string profile,
        VcpOperationReport report)
    {
        if (!args.Json)
        {
            Reporter.WriteSettingsOperation(stdout, report);
            return;
        }

        JsonReporter.WriteSettingsApply(
            new JsonSettingsApplyResponse(profile, report.AnyFailed, OperationRows(report)), stdout);
    }

    private static void WriteMutation(
        ParsedArgs args,
        TextWriter stdout,
        SettingsOperation operation,
        VcpOperationReport report)
    {
        if (!args.Json)
        {
            Reporter.WriteSettingsOperation(stdout, report);
            return;
        }

        var rows = OperationRows(report);

        if (operation == SettingsOperation.Adjust)
            JsonReporter.WriteSettingsAdjust(new JsonSettingsAdjustResponse(report.AnyFailed, rows), stdout);
        else
            JsonReporter.WriteSettingsCycle(new JsonSettingsCycleResponse(report.AnyFailed, rows), stdout);
    }

    private static JsonVcpOperationRow[] OperationRows(VcpOperationReport report) =>
        report.Results.Select(result => new JsonVcpOperationRow(
            result.Alias,
            result.EdidSerial,
            result.Setting,
            VcpCode.Format(result.Code),
            result.Before,
            result.Target,
            result.Maximum,
            result.Outcome.ToString(),
            result.Detail)).ToArray();

    private enum SettingsOperation
    {
        Unknown,
        Inspect,
        Adjust,
        Cycle,
        Profiles,
        Capture,
        Apply,
        Delete,
        Export,
        Diff,
        Import
    }

    private sealed record SettingsRequest(
        SettingsOperation Operation,
        string? Alias,
        bool All,
        VcpSettingDefinition? Setting,
        long Delta,
        IReadOnlyList<uint>? Values,
        string? Profile,
        IReadOnlyList<VcpSettingDefinition>? Settings,
        string? Path = null);
}

internal sealed class SettingsCommandRuntime
{
    private readonly Func<IDisposable> _enterHardware;
    private readonly Func<string, IDisposable> _enterConfig;
    private readonly Func<string, DdcMuxConfig> _loadFullWhileLocked;
    private readonly Func<string, DdcMuxConfig> _loadFullDuringHardware;
    private readonly Action<DdcMuxConfig, string> _saveWhileLocked;

    public SettingsCommandRuntime(
        Func<IDisposable> enterHardware,
        Func<string, IDisposable> enterConfig,
        Func<string, DdcMuxConfig> loadFullWhileLocked,
        Action<DdcMuxConfig, string> saveWhileLocked,
        Func<string, DdcMuxConfig>? loadFullDuringHardware = null)
    {
        _enterHardware = enterHardware;
        _enterConfig = enterConfig;
        _loadFullWhileLocked = loadFullWhileLocked;
        _loadFullDuringHardware = loadFullDuringHardware ?? loadFullWhileLocked;
        _saveWhileLocked = saveWhileLocked;
    }

    public static SettingsCommandRuntime Default { get; } = new(
        AcquireHardware,
        path => ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30)),
        path => ConfigStore.LoadFullForUpdateWhileLocked(path).Config,
        (config, path) => ConfigStore.SaveWhileLocked(config, path),
        path => ConfigStore.LoadFullForHardwarePhase(path).Config);

    public IDisposable EnterHardware() => _enterHardware();

    public IDisposable EnterConfig(string path) => _enterConfig(path);

    public DdcMuxConfig LoadFullWhileLocked(string path) => _loadFullWhileLocked(path);

    public DdcMuxConfig LoadFullDuringHardware(string path) => _loadFullDuringHardware(path);

    public void SaveWhileLocked(DdcMuxConfig config, string path) => _saveWhileLocked(config, path);

    public static SettingsCommandRuntime ForTesting(
        Func<string, DdcMuxConfig>? loadFullWhileLocked = null,
        Action<DdcMuxConfig, string>? saveWhileLocked = null,
        Action? afterHardwarePhase = null) =>
        new(
            () => new NoopScope(afterHardwarePhase),
            _ => new NoopScope(),
            loadFullWhileLocked ?? (_ => new DdcMuxConfig()),
            saveWhileLocked ?? ((_, _) => { }));

    private static IDisposable AcquireHardware()
    {
        if (HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
            return hardwareLock!;

        throw new HardwareUnavailableException();
    }

    private sealed class NoopScope(Action? after = null) : IDisposable
    {
        public void Dispose() => after?.Invoke();
    }
}

internal sealed class HardwareUnavailableException : Exception;
