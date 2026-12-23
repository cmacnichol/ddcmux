using DdcMux.Core;

namespace DdcMux.Cli;

public static class CycleFlow
{
    public static SwitchReport Cycle(CommandContext ctx, bool verify)
    {
        var resolver = new MonitorResolver(ctx.Hardware, ctx.Config);
        var planner = new SwitchPlanner(resolver, ctx.Config);
        var probe = ActiveSourceProbe.Determine(ctx, resolver, planner);
        var target = planner.NextSource(probe.ActiveSource);

        return SwitchFlow.Apply(ctx, target, verify, skipUnchanged: false);
    }
}

public static class CycleCommand
{
    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext) =>
        CommandExecution.Run(args, 0, "Usage: ddcmux", createContext,
            ctx => CycleFlow.Cycle(ctx, args.ShouldVerify));

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);
}
