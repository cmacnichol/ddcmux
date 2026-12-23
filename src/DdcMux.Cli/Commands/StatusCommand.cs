using DdcMux.Core;
using Spectre.Console;

namespace DdcMux.Cli;

public static class StatusCommand
{
    /// <summary>Runs a supplied context while owning the global hardware lock.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);

    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext) =>
        args.Operands.Length != 0
            ? Reporter.WriteCommandError(args, "Usage: ddcmux status", ExitCode.ConfigError)
            : CommandExecution.RunWithProfile(
                args,
                createContext,
                context => RunUnderHardwareLock(args, context));

    private static ExitCode RunUnderHardwareLock(ParsedArgs args, CommandContext ctx)
    {
        var resolver = new MonitorResolver(ctx.Hardware, ctx.Config);
        var live = resolver.Snapshot();

        if (live.Count == 0)
        {
            return Reporter.WriteCommandError(args, "No monitors detected.", ExitCode.NoHardware);
        }

        var readings = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (args.Json)
            return WriteJsonStatus(ctx, resolver, live, readings);

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Monitor");
        table.AddColumn("Model");
        table.AddColumn("Input");
        table.AddColumn("Source");

        foreach (var monitor in live)
        {
            var configured = ctx.Config.FindBySerial(monitor.Identity.EdidSerial);
            var reading = ctx.Hardware.Read(monitor.Ref, VcpCode.InputSelect);

            string input, source;
            if (reading.Ok)
            {
                readings[monitor.Identity.EdidSerial] = reading.Current;
                input = reading.Current.ToString();
                source = configured?.LabelForInput(reading.Current) is { } label
                    ? Markup.Escape(label)
                    : "[dim]unmapped[/]";
            }
            else
            {
                input = "[yellow]unreadable[/]";
                source = "[dim]unknown[/]";
            }

            table.AddRow(
                configured is null ? "[dim]no alias[/]" : Markup.Escape(configured.Alias),
                Markup.Escape(monitor.Identity.Model),
                input,
                source);
        }

        AnsiConsole.Write(table);

        var active = new SwitchPlanner(resolver, ctx.Config).ActiveSource(readings);
        if (active is not null)
            AnsiConsole.MarkupLineInterpolated($"Active source: [green]{active}[/]");
        else
            AnsiConsole.MarkupLine("Active source: [yellow]mixed[/] (matches no configured source)");

        foreach (var configured in ctx.Config.Monitors)
        {
            if (!live.Any(m => string.Equals(
                    m.Identity.EdidSerial,
                    configured.EdidSerial,
                    StringComparison.OrdinalIgnoreCase)))
            {
                Reporter.WriteWarning(
                    $"'{configured.Alias}' (serial {configured.EdidSerial}) is not connected.");
            }
        }

        if (ctx.Config.DesiredSource is { } desired && active is not null && active != desired)
        {
            Reporter.WriteWarning(
                $"Desired source is '{desired}' but the current state is '{active}'. " +
                "Run 'ddcmux reconcile' to re-apply it.");
        }

        return ExitCode.Ok;
    }

    private static ExitCode WriteJsonStatus(
        CommandContext ctx,
        MonitorResolver resolver,
        IReadOnlyList<DiscoveredMonitor> live,
        Dictionary<string, uint> readings)
    {
        var rows = new List<JsonStatusRow>();
        foreach (var monitor in live)
        {
            var configured = ctx.Config.FindBySerial(monitor.Identity.EdidSerial);
            var reading = ctx.Hardware.Read(monitor.Ref, VcpCode.InputSelect);
            if (reading.Ok)
            {
                readings[monitor.Identity.EdidSerial] = reading.Current;
                rows.Add(new JsonStatusRow(
                    configured?.Alias ?? "-",
                    monitor.Identity.Model,
                    reading.Current,
                    configured?.LabelForInput(reading.Current),
                    Reachable: true));
            }
            else
            {
                rows.Add(new JsonStatusRow(
                    configured?.Alias ?? "-",
                    monitor.Identity.Model,
                    Value: null,
                    Source: null,
                    Reachable: false));
            }
        }

        JsonReporter.WriteStatus(new JsonStatusResponse(ctx.Config.DesiredSource, rows));

        var active = new SwitchPlanner(resolver, ctx.Config).ActiveSource(readings);
        foreach (var configured in ctx.Config.Monitors)
        {
            if (!live.Any(m => string.Equals(
                    m.Identity.EdidSerial,
                    configured.EdidSerial,
                    StringComparison.OrdinalIgnoreCase)))
            {
                Reporter.WriteWarning(
                    $"'{configured.Alias}' (serial {configured.EdidSerial}) is not connected.");
            }
        }

        if (ctx.Config.DesiredSource is { } desired && active is not null && active != desired)
        {
            Reporter.WriteWarning(
                $"Desired source is '{desired}' but the current state is '{active}'. " +
                "Run 'ddcmux reconcile' to re-apply it.");
        }

        return ExitCode.Ok;
    }
}
