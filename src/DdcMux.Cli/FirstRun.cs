using DdcMux.Cli.Setup;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware;

namespace DdcMux.Cli;

public static class FirstRun
{
    /// <summary>
    /// Commands that cannot do anything useful without a saved profile. list/doctor/get/set/setup
    /// and selftest deliberately are not here: they work directly or create/diagnose a profile.
    /// </summary>
    public static bool RequiresProfile(string? command) => command is null or
        "switch" or "profile" or "toggle" or "status" or "reconcile";

    /// <summary>
    /// No saved profile: run the wizard rather than failing with an unknown-source error.
    ///
    /// The caller already holds HardwareLock, so this uses SetupCommand's lock-free overload. A
    /// first run writes nothing to hardware unless the user explicitly probes an input.
    /// </summary>
    public static ExitCode LaunchSetup(ParsedArgs args, CommandContext ctx)
    {
        if (args.Json)
        {
            const string message =
                "No monitor profile found and 'ddcmux setup' is interactive. Run 'ddcmux setup' without " +
                "--json to configure your monitors.";

            return Reporter.WriteCommandError(args, message, ExitCode.ConfigError);
        }

        Reporter.WriteInfo("No monitor profile found. Starting setup.");
        var setupArgs = args with
        {
            Command = "setup",
            Operands = []
        };
        return SetupRunner(setupArgs, ctx);
    }

    /// <summary>
    /// How LaunchSetup starts the wizard. Tests replace this and restore it; production never
    /// changes it.
    /// </summary>
    internal static Func<ParsedArgs, CommandContext, ExitCode> SetupRunner { get; set; } =
        (args, ctx) => SetupCommand.CanPrompt()
            ? SetupCommand.Run(args, ctx, new ConsoleWizardIo(), CreateIdentifier(ctx.Hardware))
            : SetupCommand.RefuseWithoutConsole(args);

    /// <summary>
    /// Bare first run must remain read-only until the user explicitly chooses to probe an input.
    /// If an overlay cannot be shown, identification is omitted instead of flashing brightness.
    /// Explicit <c>ddcmux setup</c> continues to use the normal brightness fallback.
    /// </summary>
    internal static IMonitorIdentifier CreateIdentifier(IMonitorHardware hardware) =>
        new Win32Identifier(hardware, allowBrightnessFallback: false);
}
