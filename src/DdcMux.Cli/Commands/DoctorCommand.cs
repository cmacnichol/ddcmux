using DdcMux.Core;
using Spectre.Console;

namespace DdcMux.Cli;

public sealed record DoctorFinding(string Subject, bool Ok, string Detail);

public static class DoctorFlow
{
    public static IReadOnlyList<DoctorFinding> Check(CommandContext ctx)
    {
        var findings = new List<DoctorFinding>();
        var resolver = new MonitorResolver(ctx.Hardware, ctx.Config);
        var live = resolver.Snapshot();

        if (ctx.Config.Monitors.Count == 0)
        {
            findings.Add(new DoctorFinding(
                "config",
                false,
                "No monitors are configured. Run 'ddcmux setup' to detect them."));
            return findings;
        }

        foreach (var monitor in ctx.Config.Monitors)
        {
            try
            {
                var found = resolver.Resolve(monitor.Alias);
                findings.Add(new DoctorFinding(monitor.Alias, true, found.Describe()));
            }
            catch (MonitorResolutionException ex)
            {
                findings.Add(new DoctorFinding(monitor.Alias, false, ex.Message));
            }
        }

        foreach (var monitor in ctx.Config.Monitors)
        {
            foreach (var input in monitor.Inputs)
            {
                if (input.Label is null)
                    continue;

                if (!ctx.Config.Sources.Any(
                        source => string.Equals(source, input.Label, StringComparison.OrdinalIgnoreCase)))
                {
                    findings.Add(new DoctorFinding(
                        monitor.Alias,
                        false,
                        $"Input {input.Value} is labelled '{input.Label}', which is not in the " +
                        "declared source list. 'ddcmux switch' would not find it."));
                }
            }
        }

        foreach (var monitor in ctx.Config.Monitors)
        {
            foreach (var group in monitor.Inputs
                         .Where(input => input.Label is not null)
                         .GroupBy(input => input.Label!, StringComparer.OrdinalIgnoreCase)
                         .Where(group => group.Count() > 1))
            {
                findings.Add(new DoctorFinding(
                    monitor.Alias,
                    false,
                    $"Source '{group.Key}' is on inputs " +
                    $"{string.Join(" and ", group.Select(input => input.Value))}, so ddcmux always " +
                    $"selects input {monitor.InputForLabel(group.Key)}. Run 'ddcmux setup' to choose one."));
            }
        }

        foreach (var source in ctx.Config.Sources)
        {
            var mapped = ctx.Config.Monitors.Count(monitor => monitor.InputForLabel(source) is not null);
            if (mapped == 0)
            {
                findings.Add(new DoctorFinding(
                    source,
                    false,
                    $"Source '{source}' is not on any monitor input, so switching to it does nothing. " +
                    "Run 'ddcmux setup' to choose its input, or delete it from 'sources' in config.json."));
            }
            else if (mapped < ctx.Config.Monitors.Count)
            {
                findings.Add(new DoctorFinding(
                    source,
                    true,
                    $"Source '{source}' is mapped on {mapped} of {ctx.Config.Monitors.Count} monitors. " +
                    "Intentional if only some panels reach that device."));
            }
        }

        foreach (var group in ctx.Config.Monitors
                     .GroupBy(monitor => monitor.EdidSerial, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1))
        {
            findings.Add(new DoctorFinding(
                group.Key,
                false,
                $"Aliases {string.Join(" and ", group.Select(monitor => $"'{monitor.Alias}'"))} " +
                $"share EDID serial {group.Key}, so they address the same panel and their settings will fight."));
        }

        foreach (var monitor in live)
        {
            if (ctx.Config.FindBySerial(monitor.Identity.EdidSerial) is null)
            {
                findings.Add(new DoctorFinding(
                    monitor.Identity.EdidSerial,
                    true,
                    $"{monitor.Describe()} is connected but has no alias. Run 'ddcmux setup' to name it."));
            }
        }

        return findings;
    }
}

public static class DoctorCommand
{
    public static ExitCode Run(ParsedArgs args) => Run(args, CommandContext.Create);

    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);

    private static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext)
    {
        if (args.Operands.Length != 0)
        {
            return Reporter.WriteCommandError(args, "Usage: ddcmux doctor", ExitCode.ConfigError);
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
        var findings = DoctorFlow.Check(ctx);

        if (args.Json)
        {
            JsonReporter.WriteDoctor(findings);
            return findings.Any(finding => !finding.Ok) ? ExitCode.ConfigError : ExitCode.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Subject");
        table.AddColumn("Status");
        table.AddColumn("Detail");

        foreach (var finding in findings)
        {
            table.AddRow(
                Markup.Escape(finding.Subject),
                finding.Ok ? "[green]ok[/]" : "[red]problem[/]",
                Markup.Escape(finding.Detail));
        }

        AnsiConsole.Write(table);

        var problems = findings.Count(finding => !finding.Ok);
        if (problems == 0)
        {
            AnsiConsole.MarkupLine("[green]No problems found.[/]");
            return ExitCode.Ok;
        }

        AnsiConsole.MarkupLineInterpolated($"[red]{problems} problem(s) found.[/]");
        return ExitCode.ConfigError;
    }
}
