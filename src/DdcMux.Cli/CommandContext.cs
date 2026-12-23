using DdcMux.Core;
using DdcMux.Hardware;

namespace DdcMux.Cli;

public sealed record ParsedArgs(
    string? Command,
    string[] Operands,
    bool NoVerify,
    bool Json,
    bool Help,
    bool Verify = false,
    bool All = false,
    bool IncludeInput = false,
    int? Seconds = null)
{
    /// <summary>
    /// Verification is on by default; --no-verify is the only thing that turns it off. --verify
    /// spells the default out for callers that want it in the command line, and conflicting flags
    /// are rejected in Program.Run before any command sees them.
    /// </summary>
    public bool ShouldVerify => !NoVerify;
}

public static class ArgParser
{
    public static ParsedArgs Parse(string[] args)
    {
        if (args.Length == 0)
            return new ParsedArgs(null, [], false, false, Help: false);

        string? command = null;
        var operands = new List<string>();
        var noVerify = false;
        var verify = false;
        var json = false;
        var help = false;
        var all = false;
        var includeInput = false;
        int? seconds = null;

        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg)
            {
                case "--no-verify":
                    noVerify = true;
                    continue;
                case "--verify":
                    verify = true;
                    continue;
                case "--all":
                    all = true;
                    continue;
                case "--include-input":
                    includeInput = true;
                    continue;
                case "--seconds":
                    if (seconds is not null || ++index >= args.Length ||
                        !int.TryParse(
                            args[index],
                            System.Globalization.NumberStyles.AllowLeadingSign,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var parsedSeconds))
                    {
                        throw new FormatException(
                            "--seconds requires one base-10 integer value and may be specified only once.");
                    }

                    seconds = parsedSeconds;
                    continue;
                case "--json":
                    json = true;
                    continue;
                case "--help" or "-h" or "help":
                    help = true;
                    continue;
            }

            if (command is null)
                command = arg.ToLowerInvariant();
            else
                operands.Add(arg); // source labels keep their casing
        }

        return new ParsedArgs(command, [.. operands], noVerify, json, help, verify, all, includeInput, seconds);
    }
}

/// <summary>
/// Config plus hardware. Normal contexts migrate eagerly; profile/setup contexts defer legacy
/// publication and track an optimistic write precondition across every later save.
/// </summary>
public sealed record CommandContext(DdcMuxConfig Config, string ConfigPath, IMonitorHardware Hardware)
{
    private ConfigVersion? TrackedVersion { get; set; }
    private InputConfigDocument? InputDocument { get; set; }
    private bool UsesInputView { get; set; }
    private bool PendingMigration { get; set; }

    public static CommandContext Create() =>
        Create(
            Environment.GetEnvironmentVariable,
            static () => new Win32MonitorHardware());

    internal static CommandContext Create(
        Func<string, string?> readEnvironmentVariable,
        Func<IMonitorHardware> createHardware)
    {
        var paths = CommandPaths.Resolve(readEnvironmentVariable);
        return Create(
            configPath: paths.ConfigPath,
            legacyPath: paths.LegacyPath,
            hardware: createHardware());
    }

    public static CommandContext Create(
        string configPath,
        string legacyPath,
        IMonitorHardware hardware)
    {
        var result = ConfigMigration.MigrateFileIfNeeded(legacyPath, configPath);
        if (result is not null)
        {
            ReportMigration(result);
            Reporter.WriteInfo(
                $"Migrated {result.Config.Monitors.Count} monitor(s) and " +
                $"{result.Config.Sources.Count} source(s) from the PowerShell config into " +
                $"'{configPath}'. The original file was left untouched.");
        }

        return FromInput(ConfigStore.LoadInputForUpdate(configPath), configPath, hardware);
    }

    /// <summary>
    /// Creates a context for settings commands, which require the complete configuration to be
    /// valid rather than treating settings profiles as opaque input-switching data.
    /// </summary>
    public static CommandContext CreateFullForUpdate() =>
        CreateFullForUpdate(
            Environment.GetEnvironmentVariable,
            static () => new Win32MonitorHardware());

    internal static CommandContext CreateFullForUpdate(
        Func<string, string?> readEnvironmentVariable,
        Func<IMonitorHardware> createHardware)
    {
        var paths = CommandPaths.Resolve(readEnvironmentVariable);
        return CreateFullForUpdate(
            configPath: paths.ConfigPath,
            legacyPath: paths.LegacyPath,
            hardware: createHardware());
    }

    public static CommandContext CreateFullForUpdate(
        string configPath,
        string legacyPath,
        IMonitorHardware hardware)
    {
        var result = ConfigMigration.MigrateFileIfNeeded(legacyPath, configPath);
        if (result is not null)
        {
            ReportMigration(result);
            Reporter.WriteInfo(
                $"Migrated {result.Config.Monitors.Count} monitor(s) and " +
                $"{result.Config.Sources.Count} source(s) from the PowerShell config into " +
                $"'{configPath}'. The original file was left untouched.");
        }

        var full = ConfigStore.LoadFullForUpdate(configPath);
        return new CommandContext(full.Config, configPath, hardware)
        {
            TrackedVersion = full.Version
        };
    }

    /// <summary>Creates the lock-free, input-only context used by snapshot commands.</summary>
    public static CommandContext CreateForSnapshots() =>
        CreateForSnapshots(
            Environment.GetEnvironmentVariable,
            static () => new Win32MonitorHardware());

    internal static CommandContext CreateForSnapshots(
        Func<string, string?> readEnvironmentVariable,
        Func<IMonitorHardware> createHardware)
    {
        var paths = CommandPaths.Resolve(readEnvironmentVariable);
        var input = ConfigStore.LoadInputForSnapshotPhase(paths.ConfigPath);
        return FromInput(input, paths.ConfigPath, createHardware());
    }

    public static CommandContext CreateWithDeferredMigration() =>
        CreateWithDeferredMigration(
            Environment.GetEnvironmentVariable,
            static () => new Win32MonitorHardware());

    internal static CommandContext CreateWithDeferredMigration(
        Func<string, string?> readEnvironmentVariable,
        Func<IMonitorHardware> createHardware)
    {
        var paths = CommandPaths.Resolve(readEnvironmentVariable);
        return CreateWithDeferredMigration(
            configPath: paths.ConfigPath,
            legacyPath: paths.LegacyPath,
            hardware: createHardware());
    }

    public static CommandContext CreateWithDeferredMigration(
        string configPath,
        string legacyPath,
        IMonitorHardware hardware) =>
        CreateWithDeferredMigration(
            configPath,
            legacyPath,
            hardware,
            ConfigStore.LoadInputForUpdate);

    internal static CommandContext CreateWithDeferredMigration(
        string configPath,
        string legacyPath,
        IMonitorHardware hardware,
        Func<string, VersionedInputConfig> loadInputForUpdate)
    {
        var native = loadInputForUpdate(configPath);
        if (native.Version.Exists)
        {
            return FromInput(native, configPath, hardware);
        }

        var result = ConfigMigration.LoadFileIfNeeded(legacyPath, configPath);
        if (result is not null)
        {
            ReportMigration(result);
            Reporter.WriteInfo(
                $"Loaded {result.Config.Monitors.Count} monitor(s) and " +
                $"{result.Config.Sources.Count} source(s) from the PowerShell config. " +
                "The original file was left untouched; setup has not written the native config.");

            return new CommandContext(result.Config, configPath, hardware)
            {
                TrackedVersion = native.Version,
                PendingMigration = true
            };
        }

        // The target may have appeared while the migration lock was being acquired. Capture that
        // exact state rather than returning the stale missing snapshot.
        native = loadInputForUpdate(configPath);
        return FromInput(native, configPath, hardware);
    }

    private static CommandContext FromInput(
        VersionedInputConfig input,
        string configPath,
        IMonitorHardware hardware) =>
        new(ToCompatibilityConfig(input.Document), configPath, hardware)
        {
            InputDocument = input.Document,
            TrackedVersion = input.Version,
            UsesInputView = true
        };

    private static DdcMuxConfig ToCompatibilityConfig(InputConfigDocument document) => new()
    {
        SchemaVersion = document.SchemaVersion,
        Sources = document.Sources,
        DesiredSource = document.DesiredSource,
        Monitors = document.Monitors
    };

    private static void ReportMigration(MigrationResult result)
    {
        foreach (var warning in result.Warnings)
            Reporter.WriteWarning(warning);

        if (result.Errors.Count > 0)
        {
            throw new ConfigException(
                "Migration found conflicts and was not saved. " +
                $"{string.Join(" ", result.Errors)} Run 'ddcmux setup'.");
        }
    }

    internal void PublishPendingMigration()
    {
        if (!PendingMigration)
            return;

        SaveTrackedConfig(Config);
        PendingMigration = false;
    }

    private void SaveTrackedConfig(DdcMuxConfig config)
    {
        if (!UsesInputView)
        {
            if (TrackedVersion is null)
            {
                ConfigStore.Save(config, ConfigPath);
                return;
            }

            TrackedVersion = ConfigStore.SaveIfUnchanged(config, ConfigPath, TrackedVersion);
            return;
        }

        var input = InputDocument
                    ?? throw new InvalidOperationException("Missing input config document.");
        var version = TrackedVersion
                      ?? throw new InvalidOperationException("Missing input config precondition.");
        InputDocument = input with
        {
            SchemaVersion = config.SchemaVersion,
            Sources = config.Sources,
            DesiredSource = config.DesiredSource,
            Monitors = config.Monitors
        };
        TrackedVersion = ConfigStore.SaveInputIfUnchanged(
            InputDocument,
            ConfigPath,
            version);
    }

    internal void SaveSetupConfig(DdcMuxConfig config) => SaveTrackedConfig(config);

    public void SaveConfig() => SaveTrackedConfig(Config);
}
