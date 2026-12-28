using DdcMux.Core;
using Spectre.Console;

namespace DdcMux.Cli;

/// <summary>
/// Lists the configured input profiles and the order bare <c>ddcmux</c> cycles through them.
///
/// Configuration only: no hardware lock and no enumeration, so this stays callable while a switch
/// is in flight. MappedMonitors surfaces a profile that only some monitors can reach, which is a
/// legitimate configuration but also the shape of a typo - <c>ddcmux doctor</c> judges which.
/// </summary>
public static class ProfilesCommand
{
    public static ExitCode Run(ParsedArgs args) => Run(args, CommandContext.Create);

    /// <summary>Runs a supplied context.</summary>
    public static ExitCode Run(ParsedArgs args, CommandContext ctx) => Run(args, () => ctx);

    internal static ExitCode Run(ParsedArgs args, Func<CommandContext> createContext)
    {
        if (args.Operands.Length != 0)
            return Reporter.WriteCommandError(args, "Usage: ddcmux profiles", ExitCode.ConfigError);

        var config = createContext().Config;

        if (config.Sources.Count == 0)
        {
            return Reporter.WriteCommandError(
                args,
                "No input profiles are configured. Run 'ddcmux setup'.",
                ExitCode.ConfigError);
        }

        var rows = config.Sources
            .Select((name, index) => new JsonProfileRow(
                name,
                index + 1,
                config.Monitors.Count(monitor => monitor.InputForLabel(name) is not null),
                string.Equals(name, config.DesiredSource, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        if (args.Json)
        {
            JsonReporter.WriteProfiles(new JsonProfilesResponse(config.DesiredSource, rows));
            return ExitCode.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Order");
        table.AddColumn("Profile");
        table.AddColumn("Monitors");
        table.AddColumn("Desired");

        foreach (var row in rows)
        {
            table.AddRow(
                row.CycleOrder.ToString(),
                Markup.Escape(row.Name),
                $"{row.MappedMonitors} of {config.Monitors.Count}",
                row.Desired ? "yes" : "");
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine(
            "[dim]Bare 'ddcmux' advances through this order and wraps. It skips a profile that no " +
            "connected monitor has.[/]");
        return ExitCode.Ok;
    }
}
