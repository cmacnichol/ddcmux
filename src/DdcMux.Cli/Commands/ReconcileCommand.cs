using DdcMux.Core;

namespace DdcMux.Cli;

public static class ReconcileFlow
{
    /// <summary>
    /// Re-applies a source, skipping monitors already correct. Reconcile is the one place a
    /// pre-read pays for itself, because most monitors are expected to be right already.
    /// </summary>
    public static SwitchReport Reconcile(
        CommandContext ctx,
        string? source,
        bool verify,
        IReadOnlyList<DiscoveredMonitor>? snapshot = null)
    {
        var target = source ?? ctx.Config.DesiredSource;

        if (string.IsNullOrWhiteSpace(target))
            throw new SwitchPlanException(
                "No source to reconcile against. Run 'ddcmux switch <source>' first, or pass a " +
                "source: 'ddcmux reconcile <source>'.");

        return SwitchFlow.Apply(ctx, target, verify, skipUnchanged: true, snapshot);
    }
}

public static class ReconcileCommand
{
    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);

    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext)
    {
        if (args.Operands.Length > 1)
        {
            return Reporter.WriteCommandError(args, "Usage: ddcmux reconcile [source]", ExitCode.ConfigError);
        }

        return CommandExecution.RunWithProfile(args, createContext, ctx =>
        {
            var snapshot = ctx.Hardware.Enumerate();
            var source = args.Operands.Length == 1 ? args.Operands[0] : null;
            var report = ReconcileFlow.Reconcile(ctx, source, args.ShouldVerify, snapshot);
            return CommandExecution.SaveAndReport(args, ctx, report, noHardware: snapshot.Count == 0);
        });
    }
}
