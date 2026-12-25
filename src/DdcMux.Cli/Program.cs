using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Cli;

public static class Program
{
    public static int Main(string[] args)
        => Run(
            args,
            CommandContext.Create,
            CommandContext.CreateWithDeferredMigration,
            CommandContext.CreateFullForUpdate,
            CommandContext.CreateForSnapshots);

    internal static int Run(string[] args, Func<CommandContext> createContext)
        => Run(args, createContext, createContext, createContext, createContext);

    internal static int Run(
        string[] args,
        Func<CommandContext> createInputContext,
        Func<CommandContext> createSettingsContext)
        => Run(args, createInputContext, createInputContext, createSettingsContext, createInputContext);

    internal static int Run(
        string[] args,
        Func<CommandContext> createContext,
        Func<CommandContext> createProfileContext,
        Func<CommandContext> createSettingsContext,
        Func<CommandContext> createSnapshotContext)
        => Run(args, parsed => Dispatch(
            parsed, createContext, createProfileContext, createSettingsContext, createSnapshotContext));

    internal static int Run(string[] args, Func<ParsedArgs, ExitCode> dispatch)
    {
        ParsedArgs parsed;
        try
        {
            parsed = ArgParser.Parse(args);
        }
        catch (FormatException exception)
        {
            var json = args.Contains("--json", StringComparer.Ordinal);
            Reporter.UseJson = json;
            return (int)Reporter.WriteCommandError(
                new ParsedArgs(null, [], false, json, Help: false),
                exception.Message,
                ExitCode.ConfigError);
        }

        Reporter.UseJson = parsed.Json;

        if (parsed.Verify && parsed.NoVerify)
        {
            return (int)Reporter.WriteCommandError(
                parsed,
                "--verify and --no-verify cannot be combined.",
                ExitCode.ConfigError);
        }

        if (parsed.Seconds is not null && parsed.Command != "identify")
        {
            return (int)Reporter.WriteCommandError(
                parsed,
                "--seconds is supported only by ddcmux identify.",
                ExitCode.ConfigError);
        }

        if (parsed.Help)
        {
            if (parsed.Json)
            {
                return (int)Reporter.WriteCommandError(
                    parsed,
                    parsed.Command is null
                        ? "A command is required."
                        : "Help output is not available with --json.",
                    ExitCode.ConfigError);
            }

            WriteUsage();
            return (int)ExitCode.Ok;
        }

        if (ValidateTopLevelFlags(parsed) is { } optionError)
        {
            return (int)Reporter.WriteCommandError(
                parsed,
                optionError,
                ExitCode.ConfigError);
        }

        try
        {
            return (int)dispatch(parsed);
        }
        catch (MonitorResolutionException ex)
        {
            return WriteConfigError(parsed, ex);
        }
        catch (SwitchPlanException ex)
        {
            return WriteConfigError(parsed, ex);
        }
        catch (ConfigException ex)
        {
            return WriteConfigError(parsed, ex);
        }
        catch (SetupException ex)
        {
            return WriteConfigError(parsed, ex);
        }
        catch (FormatException ex)
        {
            return WriteConfigError(parsed, ex);
        }
    }

    private static int WriteConfigError(ParsedArgs parsed, Exception exception) =>
        (int)Reporter.WriteCommandError(parsed, exception.Message, ExitCode.ConfigError);

    private static string? ValidateTopLevelFlags(ParsedArgs parsed)
    {
        if ((parsed.Verify || parsed.NoVerify) &&
            parsed.Command is not (null or "switch" or "profile" or "toggle" or "reconcile" or "set" or "settings" or "power"))
        {
            return "--verify and --no-verify are supported only by commands that perform a configurable write.";
        }

        if (parsed.All && parsed.Command is not ("settings" or "power" or "identify"))
            return "--all is supported only by ddcmux settings, ddcmux power, and ddcmux identify.";

        if (parsed.IncludeInput && parsed.Command != "settings")
            return "--include-input is supported only by ddcmux settings import.";

        return null;
    }

    private static ExitCode Dispatch(
        ParsedArgs parsed,
        Func<CommandContext> createContext,
        Func<CommandContext> createProfileContext,
        Func<CommandContext> createSettingsContext,
        Func<CommandContext> createSnapshotContext)
    {
        if (FirstRun.RequiresProfile(parsed.Command))
            return DispatchProfileCommand(parsed, createProfileContext);

        return parsed.Command switch
        {
            "list" => ListCommand.Run(parsed),
            "profiles" => ProfilesCommand.Run(parsed, createContext),
            "doctor" => DoctorCommand.Run(parsed),
            "setup" => SetupCommand.Run(parsed),
            "selftest" => SelfTestCommand.Run(parsed, createContext),
            "get" => RawCommand.RunGet(parsed),
            "set" => RawCommand.RunSet(parsed),
            "power" => (ExitCode)PowerCommand.Run(parsed, Console.Out, Console.Error, createSnapshotContext),
            "identify" => (ExitCode)IdentifyCommand.Run(parsed, Console.Out, Console.Error, createSnapshotContext),
            "settings" => (ExitCode)SettingsCommand.Run(
                parsed,
                Console.Out,
                Console.Error,
                IsSnapshotSettingsOperation(parsed) ? createSnapshotContext : createSettingsContext),
            _ => UnknownCommand(parsed)
        };
    }

    private static ExitCode DispatchProfileCommand(
        ParsedArgs parsed,
        Func<CommandContext> createContext) => parsed.Command switch
    {
        null => CycleCommand.Run(parsed, createContext),
        "switch" => SwitchCommand.Run(parsed, createContext),
        "profile" => ProfileCommand.Run(parsed, createContext),
        "toggle" => ToggleCommand.Run(parsed, createContext),
        "status" => StatusCommand.Run(parsed, createContext),
        "reconcile" => ReconcileCommand.Run(parsed, createContext),
        _ => UnknownCommand(parsed)
    };

    private static bool IsSnapshotSettingsOperation(ParsedArgs parsed) =>
        parsed.Operands.FirstOrDefault()?.ToLowerInvariant() is "export" or "diff" or "import";

    private static ExitCode UnknownCommand(ParsedArgs parsed)
    {
        var exitCode = Reporter.WriteCommandError(
            parsed,
            $"Unknown command '{parsed.Command}'.",
            ExitCode.ConfigError);

        if (!parsed.Json)
            WriteUsage();

        return exitCode;
    }

    private static void WriteUsage()
    {
        Console.WriteLine("""
            ddcmux - monitor input switching over DDC/CI

            Usage:
              ddcmux                              switch to the next source (no arguments: for Stream Deck)
              ddcmux settings inspect|adjust|cycle|profiles|capture|apply|delete|export|diff|import
              ddcmux power on|off|toggle
              ddcmux identify
              ddcmux switch <source>              select a source on every monitor that has it
              ddcmux profile <name>               apply one named input profile (same as switch)
              ddcmux profiles                     list input profiles and their cycle order
              ddcmux toggle <sourceA> <sourceB>   alternate between two sources
              ddcmux status                       show each monitor's current source
              ddcmux reconcile [source]           re-apply a source where it did not stick
              ddcmux list                         list connected monitors
              ddcmux doctor                       validate the configuration
              ddcmux setup                        guided setup: name monitors and inputs
              ddcmux selftest                     check DDC/CI works (brightness only, restores it)
              ddcmux get <monitor> <vcp>          read a raw VCP code (hex, e.g. 60)
              ddcmux set <monitor> <vcp> <value>  write a raw VCP code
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
              ddcmux power <on|off|toggle> <monitor|--all>
                'on' always fails for now, and 'toggle' can only turn monitors off: use the monitor's
                power button to turn it back on. Managed power has no hard-off or numeric value path;
                off is acknowledged but cannot be read-back verified.
                Raw `ddcmux set <monitor> D6 5` is hazardous and may require physical power cycling
                to recover the panel.
              ddcmux identify <monitor|--all> [--seconds <1-30>]
                show a temporary overlay; brightness fallback is restored before reporting.
              ddcmux help                         this text

            Options:
              --verify      confirm the write took effect (the default)
              --no-verify   write without confirming (fastest; no guarantee)
              --json        machine-readable output where supported
              -h, --help    this text

            --verify and --no-verify cannot be combined.

            Exit codes: 0 ok, 1 partial, 2 config/usage error, 3 no monitors.
            """);
    }
}
