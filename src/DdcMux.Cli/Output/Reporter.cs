using DdcMux.Core;
using DdcMux.Core.Setup;
using Spectre.Console;

namespace DdcMux.Cli;

public static class Reporter
{
    public static bool UseJson { get; set; }

    public static void WriteInfo(string message)
    {
        if (UseJson)
            Console.Error.WriteLine(message);
        else
            AnsiConsole.MarkupLineInterpolated($"[dim]{message}[/]");
    }

    public static void WriteWarning(string message)
    {
        if (UseJson)
            Console.Error.WriteLine($"warning: {message}");
        else
            AnsiConsole.MarkupLineInterpolated($"[yellow]warning:[/] {message}");
    }

    public static void WriteError(string message)
    {
        if (UseJson)
            Console.Error.WriteLine($"error: {message}");
        else
            AnsiConsole.MarkupLineInterpolated($"[red]error:[/] {message}");
    }

    /// <summary>
    /// Reports a command failure without letting JSON mode leak a human diagnostic onto stdout.
    /// </summary>
    public static ExitCode WriteCommandError(ParsedArgs args, string message, ExitCode exitCode)
    {
        if (args.Json)
        {
            Console.Error.WriteLine($"error: {message}");
            JsonReporter.WriteError(new JsonErrorResponse(message, (int)exitCode));
        }
        else
        {
            WriteError(message);
        }

        return exitCode;
    }

    public static ExitCode ExitCodeFor(SwitchReport report) =>
        report.AnyFailed ? ExitCode.Partial : ExitCode.Ok;

    public static void WriteReport(SwitchReport report, string? failureLogPath = null)
    {
        failureLogPath ??= FailureLog.DefaultPath;
        if (report.Results.Count == 0)
        {
            WriteInfo("Nothing to do.");
            return;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Monitor");
        table.AddColumn("VCP");
        table.AddColumn("Target");
        table.AddColumn("Result");

        foreach (var result in report.Results)
        {
            table.AddRow(
                Markup.Escape(result.Alias),
                VcpCode.Format(result.Code),
                result.Target.ToString(),
                Decorate(result.Outcome));
        }

        AnsiConsole.Write(table);

        // Details only for the outcomes that need explaining.
        foreach (var result in report.Results)
        {
            if (result.Detail is not null &&
                result.Outcome is SwitchOutcome.Failed or
                    SwitchOutcome.NoSourceOnTarget or
                    SwitchOutcome.Absent or
                    SwitchOutcome.NotMapped or
                    SwitchOutcome.Collision)
            {
                AnsiConsole.MarkupLineInterpolated($"  [dim]{result.Alias}:[/] {result.Detail}");
            }
        }

        FailureLog.Record(report, failureLogPath);

        if (report.AnyFailed)
            WriteInfo($"Failures were logged to {failureLogPath}");
    }

    public static void WriteSettingsInspect(
        TextWriter output,
        IReadOnlyList<InspectedMonitor> monitors)
    {
        output.WriteLine("Monitor\tModel\tSetting\tValue\tMaximum\tWritable\tResult");
        foreach (var monitor in monitors)
        {
            foreach (var setting in monitor.Settings)
            {
                output.WriteLine(
                    $"{monitor.Alias}\t{monitor.Model}\t{setting.Name}\t" +
                    $"{setting.Value?.ToString() ?? "-"}\t" +
                    $"{setting.Maximum?.ToString() ?? "-"}\t" +
                    $"{(setting.WriteEnabled ? "yes" : "no")}\t" +
                    $"{(setting.Readable ? "readable" : setting.Detail)}");
            }
        }
    }

    public static ExitCode ExitCodeFor(VcpOperationReport report) =>
        report.AnyFailed ? ExitCode.Partial : ExitCode.Ok;

    public static ExitCode ExitCodeFor(IReadOnlyList<IdentificationResult> results) =>
        results.Any(result => string.Equals(result.Outcome, "Failed", StringComparison.Ordinal))
            ? ExitCode.Partial
            : ExitCode.Ok;

    public static void WriteIdentification(TextWriter output, IReadOnlyList<IdentificationResult> results)
    {
        output.WriteLine("Monitor\tSerial\tModel\tMethod\tSeconds\tOutcome\tDetail");
        foreach (var result in results)
        {
            output.WriteLine(
                $"{result.Alias}\t{result.EdidSerial}\t{result.Model}\t{result.Method}\t" +
                $"{result.DurationSeconds}\t{result.Outcome}\t{result.Detail ?? "-"}");
        }
    }

    public static void WriteSettingsOperation(TextWriter output, VcpOperationReport report)
    {
        output.WriteLine("Monitor\tSetting\tBefore\tTarget\tMaximum\tOutcome\tDetail");
        foreach (var result in report.Results)
        {
            output.WriteLine(
                $"{result.Alias}\t{result.Setting ?? VcpCode.Format(result.Code)}\t" +
                $"{result.Before?.ToString() ?? "-"}\t" +
                $"{result.Target?.ToString() ?? "-"}\t" +
                $"{result.Maximum?.ToString() ?? "-"}\t" +
                $"{result.Outcome}\t{result.Detail ?? "-"}");
        }
    }

    private static string Decorate(SwitchOutcome outcome) => outcome switch
    {
        SwitchOutcome.Applied => "[green]applied[/]",
        SwitchOutcome.AlreadyCorrect => "[green]already correct[/]",
        SwitchOutcome.Recovered => "[green]recovered[/] [dim](retried)[/]",
        SwitchOutcome.NoSourceOnTarget => "[yellow]no live source[/]",
        SwitchOutcome.Absent => "[yellow]not connected[/]",
        SwitchOutcome.NotMapped => "[yellow]no input for this source[/]",
        SwitchOutcome.Collision => "[yellow]configuration collision[/]",
        SwitchOutcome.Failed => "[red]failed[/]",
        _ => outcome.ToString()
    };
}
