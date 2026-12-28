using DdcMux.Cli.Setup;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware;

namespace DdcMux.Cli;

/// <summary>
/// The guided discovery wizard. It owns the global hardware lock for its whole duration because
/// nothing else should touch the I2C bus while a user is probing inputs.
/// </summary>
public static class SetupCommand
{
    /// <summary>Tests replace this and restore it; production never changes it.</summary>
    internal static Func<bool> CanPrompt { get; set; } = ConsoleWizardIo.CanPrompt;

    public static ExitCode Run(ParsedArgs args)
    {
        if (args.Operands.Length > 0)
            return RefuseOperands(args);

        if (args.Json)
            return RefuseJson(args);

        if (!CanPrompt())
            return RefuseWithoutConsole(args);

        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
        {
            return Reporter.WriteCommandError(
                args,
                "Another ddcmux instance is using the monitors. Try again in a moment.",
                ExitCode.Partial);
        }

        using (hardwareLock)
        {
            var ctx = CommandContext.CreateWithDeferredMigration();
            return Run(args, ctx, new ConsoleWizardIo(), new Win32Identifier(ctx.Hardware));
        }
    }

    /// <summary>
    /// The testable core. The caller already owns HardwareLock, either through Run above or through
    /// CommandExecution's first-run route.
    /// </summary>
    public static ExitCode Run(
        ParsedArgs args,
        CommandContext ctx,
        IWizardIo io,
        IMonitorIdentifier identifier)
    {
        if (args.Operands.Length > 0)
            return RefuseOperands(args);

        if (args.Json)
            return RefuseJson(args);

        // Saved collisions are already knowable and should fail before the seconds-per-panel
        // capabilities scan. Live collisions are added to the same validation after discovery.
        SetupModel.ValidateIdentities([], ctx.Config);

        var monitors = SetupWizard.Gather(ctx.Hardware);
        if (monitors.Count == 0)
        {
            return Reporter.WriteCommandError(
                args,
                "No monitors detected. Check that they are powered on and that DDC/CI is enabled " +
                "in their on-screen menus, then run 'ddcmux setup' again.",
                ExitCode.NoHardware);
        }

        SetupModel.ValidateIdentities(monitors, ctx.Config);

        var thisPc = io.AskThisPcName(
            ctx.Config.Sources.Count > 0 ? ctx.Config.Sources[0] : "This PC");
        var model = SetupModel.Create(monitors, thisPc, ctx.Config);

        if (!SetupWizard.Run(model, io, identifier, new InputProbe(ctx.Hardware)))
        {
            Reporter.WriteWarning("Setup cancelled. Nothing was saved.");
            return ExitCode.ConfigError;
        }

        ctx.SaveSetupConfig(model.ToConfig(ctx.Config));

        Reporter.WriteInfo(
            $"Saved {model.Monitors.Count} monitor(s) and {model.Sources.Count} source(s) to " +
            $"'{ctx.ConfigPath}'. Try 'ddcmux status', then 'ddcmux switch <source>'.");

        return ExitCode.Ok;
    }

    private static ExitCode RefuseJson(ParsedArgs args) =>
        Reporter.WriteCommandError(
            args,
            "'ddcmux setup' is interactive and has no --json form. Run it without --json.",
            ExitCode.ConfigError);

    internal static ExitCode RefuseWithoutConsole(ParsedArgs args) =>
        Reporter.WriteCommandError(
            args,
            "Setup asks questions, so it needs an interactive terminal. Open PowerShell or Windows " +
            "Terminal and run 'ddcmux setup' there, without redirecting its input or output.",
            ExitCode.ConfigError);

    private static ExitCode RefuseOperands(ParsedArgs args) =>
        Reporter.WriteCommandError(
            args,
            "Usage: ddcmux setup",
            ExitCode.ConfigError);
}
