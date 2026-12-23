using DdcMux.Core;
using Spectre.Console;

namespace DdcMux.Cli;

public static class ListCommand
{
    public static ExitCode Run(ParsedArgs args) => Run(args, CommandContext.Create);

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);

    private static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext)
    {
        if (args.Operands.Length != 0)
        {
            return Reporter.WriteCommandError(args, "Usage: ddcmux list", ExitCode.ConfigError);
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
            return RunUnderHardwareLock(args, createContext());
        }
    }

    private static ExitCode RunUnderHardwareLock(ParsedArgs args, CommandContext ctx)
    {
        var live = ctx.Hardware.Enumerate();

        if (live.Count == 0)
        {
            return Reporter.WriteCommandError(args, "No monitors detected.", ExitCode.NoHardware);
        }

        if (args.Json)
        {
            JsonReporter.WriteList(live.Select(monitor => new JsonListedMonitor(
                ctx.Config.FindBySerial(monitor.Identity.EdidSerial)?.Alias ?? "-",
                monitor.Identity.EdidSerial,
                monitor.Identity.Model,
                monitor.Identity.Uid)).ToArray());
            return ExitCode.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Alias");
        table.AddColumn("Model");
        table.AddColumn("EDID serial");
        table.AddColumn("UID");
        table.AddColumn("Display");
        table.AddColumn("Bounds");
        table.AddColumn("Primary");

        foreach (var monitor in live)
        {
            table.AddRow(
                Markup.Escape(ctx.Config.FindBySerial(monitor.Identity.EdidSerial)?.Alias ?? "-"),
                Markup.Escape(monitor.Identity.Model),
                Markup.Escape(monitor.Identity.EdidSerial),
                monitor.Identity.Uid.ToString(),
                Markup.Escape(monitor.GdiName),
                monitor.Bounds?.ToString() ?? "-",
                monitor.Primary ? "yes" : "");
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine(
            "[dim]Display names change when Windows renumbers; EDID serial does not.[/]");
        return ExitCode.Ok;
    }
}
