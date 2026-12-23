using DdcMux.Core;

namespace DdcMux.Cli;

public static class ToggleFlow
{
    /// <summary>
    /// Decides direction from as few reads as possible. The source map turns an input value back
    /// into a source label, so one monitor usually settles it: 61ms instead of 183ms. Monitors that
    /// cannot be read are skipped rather than guessed at.
    /// </summary>
    public static SwitchReport Toggle(CommandContext ctx, string sourceA, string sourceB, bool verify)
    {
        var resolver = new MonitorResolver(ctx.Hardware, ctx.Config);
        var planner = new SwitchPlanner(resolver, ctx.Config);
        var sourceAPlan = planner.PlanSource(sourceA);
        var sourceBPlan = planner.PlanSource(sourceB);
        var probe = ActiveSourceProbe.Determine(ctx, resolver, planner);

        if (probe.EveryReadFailed)
        {
            return new SwitchReport(
            [
                new MonitorResult("toggle", VcpCode.InputSelect, 0, SwitchOutcome.Failed, null,
                    "Could not read the current input from any connected monitor.")
            ]);
        }

        // On sourceA go to sourceB; otherwise go to sourceA. Matching neither also picks sourceA.
        var target = string.Equals(probe.ActiveSource, sourceAPlan.SourceLabel, StringComparison.OrdinalIgnoreCase)
            ? sourceBPlan.SourceLabel
            : sourceAPlan.SourceLabel;

        return SwitchFlow.Apply(ctx, target, verify, skipUnchanged: false);
    }
}

/// <summary>Reads only until a configured source is recognised, skipping unreadable panels.</summary>
public static class ActiveSourceProbe
{
    public static (string? ActiveSource, bool EveryReadFailed) Determine(
        CommandContext ctx,
        MonitorResolver resolver,
        SwitchPlanner planner)
    {
        var readings = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        bool attemptedRead = false;
        bool readSucceeded = false;

        foreach (var monitor in resolver.Snapshot())
        {
            if (string.IsNullOrEmpty(monitor.Identity.EdidSerial)) continue;

            attemptedRead = true;
            var reading = ctx.Hardware.Read(monitor.Ref, VcpCode.InputSelect);
            if (!reading.Ok) continue;

            readSucceeded = true;
            readings[monitor.Identity.EdidSerial] = reading.Current;

            var active = planner.ActiveSource(readings);
            if (active is not null) return (active, EveryReadFailed: false);
        }

        return (ActiveSource: null, EveryReadFailed: attemptedRead && !readSucceeded);
    }
}

public static class ToggleCommand
{
    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext) =>
        CommandExecution.Run(args, 2, "Usage: ddcmux toggle <sourceA> <sourceB>", createContext,
            ctx => ToggleFlow.Toggle(ctx, args.Operands[0], args.Operands[1], args.ShouldVerify));

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);
}
