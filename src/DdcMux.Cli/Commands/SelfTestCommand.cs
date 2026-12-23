using DdcMux.Core;
using DdcMux.Core.Setup;
using Spectre.Console;

namespace DdcMux.Cli;

/// <summary>
/// Proves the DDC/CI path against real panels without touching input select.
/// </summary>
public static class SelfTestCommand
{
    public static ExitCode Run(ParsedArgs args) => Run(args, CommandContext.Create);

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext context) =>
        Run(args, () => context);

    internal static ExitCode Run(
        ParsedArgs args,
        Func<CommandContext> createContext)
    {
        if (args.Operands.Length != 0)
        {
            return Reporter.WriteCommandError(
                args,
                "Usage: ddcmux selftest",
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
            return RunUnderHardwareLock(args, createContext());
        }
    }

    private static ExitCode RunUnderHardwareLock(
        ParsedArgs args,
        CommandContext context)
    {
        var report = new SelfTest(context.Hardware).Run(context.Config);

        if (report.Results.Count == 0)
        {
            return Reporter.WriteCommandError(
                args,
                "No monitors detected. Check that they are powered on and connected.",
                ExitCode.NoHardware);
        }

        if (args.Json)
        {
            JsonReporter.WriteSelfTest(report);
            return report.AnyFailed ? ExitCode.Partial : ExitCode.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Monitor");
        table.AddColumn("Serial");
        table.AddColumn("Result");
        table.AddColumn("Detail");

        foreach (var result in report.Results)
        {
            table.AddRow(
                Markup.Escape(result.Alias),
                Markup.Escape(result.Serial),
                Decorate(result.Outcome),
                Markup.Escape(result.Detail));
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine(
            "[dim]Brightness only. Input select is never written by selftest.[/]");

        if (!report.AnyFailed)
        {
            AnsiConsole.MarkupLine("[green]All monitors passed.[/]");
            return ExitCode.Ok;
        }

        return ExitCode.Partial;
    }

    private static string Decorate(SelfTestOutcome outcome) => outcome switch
    {
        SelfTestOutcome.Passed => "[green]passed[/]",
        SelfTestOutcome.Unreadable => "[yellow]unreadable[/]",
        SelfTestOutcome.WriteRejected => "[red]write rejected[/]",
        SelfTestOutcome.NotRestored => "[red]not restored[/]",
        _ => Markup.Escape(outcome.ToString())
    };
}
