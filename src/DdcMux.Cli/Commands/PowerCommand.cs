using DdcMux.Core;

namespace DdcMux.Cli;

internal static class PowerCommand
{
    private const string Usage = """
        Usage:
          ddcmux power <on|off|toggle> <monitor|--all>
        """;

    public static int Run(ParsedArgs args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, CommandContext.CreateForSnapshots);

    internal static int Run(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        Func<CommandContext> createContext,
        string? failureLogPath = null)
    {
        if (!TryParse(args, out var action, out var alias, out var error))
            return WriteError(args, stdout, stderr, error!, ExitCode.ConfigError);

        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
            return WriteError(args, stdout, stderr,
                "Another ddcmux instance is using the monitors. Try again in a moment.", ExitCode.Partial);

        VcpOperationReport? report = null;
        var noHardware = false;
        try
        {
            using (hardwareLock)
            {
                var context = createContext();
                var targets = new ConfiguredMonitorSelector(context.Hardware)
                    .Select(context.Config, alias, args.All);
                if (!targets.Any(target => target.Present))
                {
                    noHardware = true;
                }
                else
                {
                    var plan = new PowerPlanner(context.Hardware).Plan(action, targets);
                    report = new VcpExecutor(context.Hardware)
                        .Execute(plan, new VcpExecutionOptions(Verify: args.ShouldVerify));
                }
            }
        }
        catch (ConfigException exception)
        {
            return WriteError(args, stdout, stderr, exception.Message, ExitCode.ConfigError);
        }

        if (noHardware)
            return WriteError(args, stdout, stderr, "No target monitors detected.", ExitCode.NoHardware);

        FailureLog.Record(report!, failureLogPath ?? FailureLog.DefaultPath);
        WriteReport(args, stdout, action, report!);
        return (int)Reporter.ExitCodeFor(report!);
    }

    private static bool TryParse(
        ParsedArgs args,
        out PowerAction action,
        out string? alias,
        out string? error)
    {
        action = default;
        alias = null;
        error = null;
        if (args.Verify && args.NoVerify)
        {
            error = "--verify and --no-verify cannot be combined.";
            return false;
        }
        if (args.IncludeInput || args.Operands.Length == 0)
            return UsageError(out error);

        action = args.Operands[0].ToLowerInvariant() switch
        {
            "on" => PowerAction.On,
            "off" => PowerAction.Off,
            "toggle" => PowerAction.Toggle,
            _ => (PowerAction)(-1)
        };
        if (!Enum.IsDefined(action) || (args.All ? args.Operands.Length != 1 : args.Operands.Length != 2))
            return UsageError(out error);
        if (action == PowerAction.Off && (args.Verify || args.NoVerify))
        {
            error = "Power off does not accept --verify or --no-verify.";
            return false;
        }

        alias = args.All ? null : args.Operands[1];
        return true;
    }

    private static bool UsageError(out string? error)
    {
        error = Usage;
        return false;
    }

    private static int WriteError(
        ParsedArgs args, TextWriter stdout, TextWriter stderr, string error, ExitCode exit)
    {
        stderr.WriteLine($"error: {error}");
        if (args.Json)
            JsonReporter.WriteError(new JsonErrorResponse(error, (int)exit), stdout);
        return (int)exit;
    }

    private static void WriteReport(
        ParsedArgs args,
        TextWriter stdout,
        PowerAction action,
        VcpOperationReport report)
    {
        if (!args.Json)
        {
            Reporter.WriteSettingsOperation(stdout, report);
            return;
        }

        var rows = report.Results.Select(result => new JsonVcpOperationRow(
            result.Alias, result.EdidSerial, result.Setting, VcpCode.Format(result.Code),
            result.Before, result.Target, result.Maximum, result.Outcome.ToString(), result.Detail)).ToArray();
        JsonReporter.WritePower(new JsonPowerResponse(
            action.ToString().ToLowerInvariant(), report.AnyFailed, rows), stdout);
    }
}
