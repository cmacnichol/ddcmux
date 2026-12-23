using System.Globalization;
using DdcMux.Core;

namespace DdcMux.Cli;

/// <summary>
/// Escape hatch for arbitrary VCP codes. Phase 1A has no profile system for non-input codes, so
/// this is how brightness and similar features are controlled.
/// </summary>
public static class RawCommand
{
    public static ExitCode RunGet(ParsedArgs args) => RunGet(args, CommandContext.Create);

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode RunGet(ParsedArgs args, CommandContext ctx) => RunGet(args, () => ctx);

    private static ExitCode RunGet(ParsedArgs args, Func<CommandContext> createContext)
    {
        if (args.Operands.Length != 2)
        {
            return Reporter.WriteCommandError(
                args,
                "Usage: ddcmux get <monitor> <vcp>   (vcp is hex, e.g. 60 or 10)",
                ExitCode.ConfigError);
        }

        if (!TryParseCode(args.Operands[1], out var code, out var codeError))
            return Reporter.WriteCommandError(args, codeError!, ExitCode.ConfigError);

        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
        {
            return Reporter.WriteCommandError(
                args,
                "Another ddcmux instance is using the monitors. Try again in a moment.",
                ExitCode.Partial);
        }

        using (hardwareLock)
        {
            var ctx = createContext();
            var monitor = new MonitorResolver(ctx.Hardware, ctx.Config).Resolve(args.Operands[0]);
            var reading = ctx.Hardware.Read(monitor.Ref, code);

            if (!reading.Ok)
            {
                return Reporter.WriteCommandError(
                    args,
                    $"VCP {VcpCode.Format(code)} could not be read from {monitor.Describe()}.",
                    ExitCode.Partial);
            }

            if (args.Json)
            {
                JsonReporter.WriteVcp(new JsonVcpResponse(
                    ctx.Config.FindBySerial(monitor.Identity.EdidSerial)?.Alias ?? monitor.Identity.EdidSerial,
                    VcpCode.Format(code),
                    reading.Current,
                    reading.Maximum));
            }
            else
            {
                Console.WriteLine(reading.Current);
            }
            return ExitCode.Ok;
        }
    }

    public static ExitCode RunSet(ParsedArgs args) => RunSet(args, CommandContext.Create);

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode RunSet(ParsedArgs args, CommandContext ctx) => RunSet(args, () => ctx);

    internal static ExitCode RunSet(
        ParsedArgs args,
        Func<CommandContext> createContext,
        string? failureLogPath = null)
    {
        if (args.Operands.Length != 3)
        {
            return Reporter.WriteCommandError(
                args,
                "Usage: ddcmux set <monitor> <vcp> <value>   (vcp is hex, value is decimal)",
                ExitCode.ConfigError);
        }

        if (!TryParseCode(args.Operands[1], out var code, out var codeError))
            return Reporter.WriteCommandError(args, codeError!, ExitCode.ConfigError);
        if (!uint.TryParse(
                args.Operands[2],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value))
        {
            return Reporter.WriteCommandError(
                args,
                $"'{args.Operands[2]}' is not a valid decimal value.",
                ExitCode.ConfigError);
        }

        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
        {
            return Reporter.WriteCommandError(
                args,
                "Another ddcmux instance is using the monitors. Try again in a moment.",
                ExitCode.Partial);
        }

        using (hardwareLock)
        {
            var ctx = createContext();
            var monitor = new MonitorResolver(ctx.Hardware, ctx.Config).Resolve(args.Operands[0]);
            var plan = new SwitchPlan(
                "manual",
                [
                    new PlannedWrite(
                        ctx.Config.FindBySerial(monitor.Identity.EdidSerial)?.Alias ??
                            monitor.Identity.EdidSerial,
                        monitor.Identity,
                        monitor.GdiName,
                        code,
                        value,
                        null)
                ],
                [],
                [],
                []);

            var report = new SwitchExecutor(ctx.Hardware)
                .ExecuteLegacyRaw(plan, new ExecuteOptions(Verify: args.ShouldVerify));

            if (args.Json)
                JsonReporter.WriteReport(report, failureLogPath);
            else
                Reporter.WriteReport(report, failureLogPath);
            return Reporter.ExitCodeFor(report);
        }
    }

    private static bool TryParseCode(string text, out byte code, out string? error)
    {
        try
        {
            code = VcpCode.Parse(text);
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            code = default;
            error = ex.Message;
            return false;
        }
    }
}
