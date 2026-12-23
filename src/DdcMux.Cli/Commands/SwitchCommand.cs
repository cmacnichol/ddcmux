using DdcMux.Core;

namespace DdcMux.Cli;

/// <summary>Shared by switch and reconcile.</summary>
public static class SwitchFlow
{
    public static SwitchReport Apply(
        CommandContext ctx,
        string source,
        bool verify,
        bool skipUnchanged,
        IReadOnlyList<DiscoveredMonitor>? snapshot = null)
    {
        var resolver = new MonitorResolver(ctx.Hardware, ctx.Config, snapshot);
        var plan = new SwitchPlanner(resolver, ctx.Config).PlanSource(source);

        var report = new SwitchExecutor(ctx.Hardware)
            .Execute(plan, new ExecuteOptions(Verify: verify, SkipUnchanged: skipUnchanged));

        // Record intent so a later invocation can reconcile anything that was absent.
        ctx.Config.DesiredSource = plan.SourceLabel;
        return report;
    }
}

public static class SwitchCommand
{
    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext) =>
        CommandExecution.Run(args, 1, "Usage: ddcmux switch <source>", createContext,
            ctx => SwitchFlow.Apply(ctx, args.Operands[0], args.ShouldVerify, skipUnchanged: false));

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);
}

internal static class CommandExecution
{
    public static ExitCode Run(
        ParsedArgs args,
        int requiredOperands,
        string usage,
        Func<CommandContext> createContext,
        Func<CommandContext, SwitchReport> apply)
    {
        if (args.Operands.Length != requiredOperands)
        {
            return Reporter.WriteCommandError(args, usage, ExitCode.ConfigError);
        }

        return RunWithProfile(args, createContext, ctx => RunUnderHardwareLock(args, ctx, apply));
    }

    public static ExitCode RunWithProfile(
        ParsedArgs args,
        Func<CommandContext> createContext,
        Func<CommandContext, ExitCode> run)
    {
        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
        {
            return Reporter.WriteCommandError(
                args,
                "Another ddcmux instance is using the monitors. Try again in a moment.",
                ExitCode.Partial);
        }

        using (hardwareLock)
        {
            var context = createContext();
            if (context.Config.Sources.Count == 0)
                return FirstRun.LaunchSetup(args, context);

            context.PublishPendingMigration();
            return run(context);
        }
    }

    private static ExitCode RunUnderHardwareLock(
        ParsedArgs args,
        CommandContext ctx,
        Func<CommandContext, SwitchReport> apply)
    {
        var noHardware = ctx.Hardware.Enumerate().Count == 0;
        return SaveAndReport(args, ctx, apply(ctx), noHardware);
    }

    /// <summary>
    /// Saves the desired source and reports what the hardware did. By this point the inputs may
    /// already have changed, so a failed save is a warning next to the report, never a replacement
    /// for it.
    /// </summary>
    public static ExitCode SaveAndReport(
        ParsedArgs args,
        CommandContext ctx,
        SwitchReport report,
        bool noHardware)
    {
        ConfigException? saveFailure = null;
        try
        {
            ctx.SaveConfig();
        }
        catch (ConfigException exception)
        {
            saveFailure = exception;
        }

        ExitCode exitCode;
        if (noHardware)
        {
            exitCode = Reporter.WriteCommandError(args, "No monitors detected.", ExitCode.NoHardware);
        }
        else
        {
            if (args.Json)
                JsonReporter.WriteReport(report);
            else
                Reporter.WriteReport(report);
            exitCode = Reporter.ExitCodeFor(report);
        }

        if (saveFailure is null)
            return exitCode;

        Reporter.WriteWarning(
            "The desired source was not saved, so 'ddcmux reconcile' may apply an earlier one. " +
            saveFailure.Message);
        return exitCode == ExitCode.Ok ? ExitCode.Partial : exitCode;
    }
}
