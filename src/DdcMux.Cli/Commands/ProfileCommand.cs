using DdcMux.Core;

namespace DdcMux.Cli;

/// <summary>
/// Applies one named input profile.
///
/// A profile <em>is</em> a schema-v3 source label: the per-monitor input mappings recorded under that
/// label are its canonical definition. This command is therefore a naming surface over the same
/// plan/execute/verify/report path as <c>switch</c>, not a second store - duplicating the mapping in a
/// profile file would create two sources of truth about the same hardware.
/// </summary>
public static class ProfileCommand
{
    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext) =>
        CommandExecution.Run(args, 1, "Usage: ddcmux profile <name>", createContext,
            ctx => SwitchFlow.Apply(ctx, args.Operands[0], args.ShouldVerify, skipUnchanged: false));

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);
}
