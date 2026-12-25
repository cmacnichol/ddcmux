using System.Globalization;
using DdcMux.Core.Setup;
using Spectre.Console;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Cli.Setup;

/// <summary>
/// The Spectre.Console front end. Holds no state and makes no decisions - it renders SetupModel and
/// turns one answer into one WizardAction.
/// </summary>
public sealed class ConsoleWizardIo : IWizardIo
{
    private const string NotConnected = "(nothing connected)";
    private const string AddNew = "(add a new device...)";
    private bool _identificationActive;

    /// <summary>
    /// Whether the prompts below can work here. Spectre throws from the first prompt when there is
    /// no keyboard to read or no ANSI terminal to draw on, as under a scheduled task or a pipe.
    /// </summary>
    internal static bool CanPrompt() =>
        !Console.IsInputRedirected &&
        !Console.IsOutputRedirected &&
        AnsiConsole.Profile.Capabilities is { Interactive: true, Ansi: true };

    /// <summary>
    /// The prompt carries typed choices rather than magic strings. A canonical source is therefore
    /// still selectable when its literal text happens to equal one of the two display sentinels.
    /// </summary>
    internal abstract record SourceChoice
    {
        internal sealed record Existing(int SourceIndex) : SourceChoice;

        internal sealed record NothingConnected : SourceChoice;

        internal sealed record AddNewSource : SourceChoice;
    }

    internal sealed record ReviewTableRow(string Alias, string Serial);

    public string AskThisPcName(string suggested)
    {
        AnsiConsole.MarkupLine("[bold]ddcmux setup[/]");
        AnsiConsole.MarkupLine(
            "Name each device that feeds your monitors, then say which input each device is on.");
        AnsiConsole.WriteLine();

        return AnsiConsole.Prompt(ThisPcNamePrompt(suggested));
    }

    internal static TextPrompt<string> ThisPcNamePrompt(string suggested) =>
        new TextPrompt<string>("What should this computer be called?")
            .DefaultValue(suggested)
            .WithConverter(Markup.Escape)
            .Validate(value => string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Error("A name is required.")
                : ValidationResult.Success());

    public WizardAction Next(SetupModel model)
    {
        if (model.Complete)
            return ReviewScreen(model);

        Render(model);

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("What next?")
                .AddChoices(
                    "Continue",
                    "Rename this monitor",
                    "Label an input",
                    "Add an input value",
                    "Test an input",
                    "Go back",
                    "Cancel setup"));

        return choice switch
        {
            "Continue" => new WizardAction.Apply(new Next()),
            "Rename this monitor" => AskAlias(model),
            "Label an input" => AskLabel(model),
            "Add an input value" => AskInputValue(),
            "Test an input" => AskProbe(model),
            "Go back" => new WizardAction.Apply(new Back()),
            _ => new WizardAction.Cancel()
        };
    }

    public void Report(string message) => Reporter.WriteWarning(message);

    public void ReportProbe(ProbeResult result)
    {
        var colour = result.Verdict switch
        {
            ProbeVerdict.Live => "green",
            ProbeVerdict.NoLiveSource => "yellow",
            _ => "red"
        };

        AnsiConsole.MarkupLineInterpolated(
            $"[{colour}]{result.Verdict}[/] on input {result.Value}: {result.Detail}");
    }

    public void SetIdentificationActive(bool active) => _identificationActive = active;

    internal static IReadOnlyList<SourceChoice> SourceChoices(SetupModel model)
    {
        var choices = Enumerable.Range(0, model.Sources.Count)
            .Select(index => (SourceChoice)new SourceChoice.Existing(index))
            .ToList();
        choices.Add(new SourceChoice.NothingConnected());
        choices.Add(new SourceChoice.AddNewSource());
        return choices;
    }

    internal static string SourceChoiceText(SetupModel model, SourceChoice choice)
    {
        var text = choice switch
        {
            SourceChoice.Existing existing => model.Sources[existing.SourceIndex],
            SourceChoice.NothingConnected => NotConnected,
            SourceChoice.AddNewSource => AddNew,
            _ => throw new InvalidOperationException(
                $"Unsupported source choice '{choice.GetType().Name}'.")
        };

        return Markup.Escape(text);
    }

    internal static WizardAction ResolveSourceChoice(
        uint value,
        SourceChoice choice,
        Func<string> askNewSource) =>
        choice switch
        {
            SourceChoice.Existing existing =>
                new WizardAction.Apply(new LabelInput(value, existing.SourceIndex)),
            SourceChoice.NothingConnected =>
                new WizardAction.Apply(new LabelInput(value, null)),
            SourceChoice.AddNewSource =>
                new WizardAction.Apply(new AddSource(askNewSource())),
            _ => throw new InvalidOperationException(
                $"Unsupported source choice '{choice.GetType().Name}'.")
        };

    internal static string DeviceCell(SetupModel model, uint value)
    {
        var label = model.LabelOf(value) is { } index
            ? Markup.Escape(model.Sources[index])
            : model.IsAnswered(value)
                ? NotConnected
                : "[dim]not answered[/]";

        var marker = value == model.Current.CurrentInput ? " [green](this PC)[/]" : "";
        return label + marker;
    }

    internal static ReviewTableRow ReviewRow(SetupModel model, int index) =>
        new(
            Markup.Escape(model.Aliases[index]),
            Markup.Escape(model.Monitors[index].Identity.EdidSerial));

    private void Render(SetupModel model)
    {
        var monitor = model.Current;
        var position = monitor.Bounds?.ToString() ?? "no desktop position";

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(
            $"[bold]Monitor {model.Index + 1} of {model.Monitors.Count}[/]  " +
            $"{Markup.Escape(monitor.Identity.Model)}  serial " +
            $"{Markup.Escape(monitor.Identity.EdidSerial)}  {Markup.Escape(position)}");
        AnsiConsole.MarkupLine(_identificationActive
            ? "[dim]Visual identification is active on this monitor right now.[/]"
            : "[yellow]Visual identification is not active. Match the model, serial, and desktop " +
              "position shown here before answering.[/]");
        AnsiConsole.MarkupLineInterpolated($"Name: [bold]{model.CurrentAlias}[/]");

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Input");
        table.AddColumn("Name");
        table.AddColumn("Evidence");
        table.AddColumn("Device");

        foreach (var value in monitor.Inputs)
        {
            table.AddRow(
                value.ToString(CultureInfo.InvariantCulture),
                Markup.Escape(InputCatalog.NameFor(value)),
                Markup.Escape(InputEvidenceText(model.EvidenceFor(value))),
                DeviceCell(model, value));
        }

        AnsiConsole.Write(table);
    }

    internal static string InputEvidenceText(InputEvidence evidence) =>
        evidence switch
        {
            InputEvidence.CapabilitiesString => "declared by monitor",
            InputEvidence.MaximumValue => "inferred from reported maximum",
            InputEvidence.StandardSet => "guessed standard value",
            InputEvidence.None => "guessed; monitor did not answer",
            InputEvidence.ManualEntry => "entered manually",
            InputEvidence.CurrentReading => "read as current input",
            _ => "unknown"
        };

    private static WizardAction AskInputValue()
    {
        var text = AnsiConsole.Prompt(
            new TextPrompt<string>("MCCS input value (decimal or 0x hex):")
                .Validate(value => TryParseInputValue(value, out _)
                    ? ValidationResult.Success()
                    : ValidationResult.Error(
                        "Enter a value from 1 to 65535, in decimal or 0x hex.")));

        _ = TryParseInputValue(text, out var value);
        return new WizardAction.AddInput(value);
    }

    internal static bool TryParseInputValue(string text, out uint value)
    {
        var trimmed = text.Trim();
        var style = NumberStyles.Integer;
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[2..];
            style = NumberStyles.AllowHexSpecifier;
        }

        return uint.TryParse(trimmed, style, CultureInfo.InvariantCulture, out value) &&
            value is > 0 and <= ushort.MaxValue;
    }

    private static WizardAction AskAlias(SetupModel model) =>
        new WizardAction.Apply(new SetAlias(
            AnsiConsole.Prompt(AliasPrompt(model.CurrentAlias))));

    internal static TextPrompt<string> AliasPrompt(string alias) =>
        new TextPrompt<string>("Name for this monitor:")
            .DefaultValue(alias)
            .WithConverter(Markup.Escape);

    private static WizardAction AskLabel(SetupModel model)
    {
        var value = AnsiConsole.Prompt(
            new SelectionPrompt<uint>()
                .Title("Which input?")
                .AddChoices(model.Current.Inputs)
                .UseConverter(input =>
                    $"{input.ToString(CultureInfo.InvariantCulture)}  " +
                    InputCatalog.NameFor(input)));

        var chosen = AnsiConsole.Prompt(
            new SelectionPrompt<SourceChoice>()
                .Title($"What is on input {value.ToString(CultureInfo.InvariantCulture)}?")
                .AddChoices(SourceChoices(model))
                .UseConverter(choice => SourceChoiceText(model, choice)));

        return ResolveSourceChoice(value, chosen, AskNewSource);
    }

    private static string AskNewSource() =>
        AnsiConsole.Prompt(
            new TextPrompt<string>("Name of the new device:")
                .Validate(text => string.IsNullOrWhiteSpace(text)
                    ? ValidationResult.Error("A name is required.")
                    : ValidationResult.Success()));

    private static WizardAction AskProbe(SetupModel model)
    {
        AnsiConsole.MarkupLine(
            "[yellow]This switches THIS MONITOR ONLY to the chosen input for a few seconds, then " +
            "puts it back.[/] If nothing is plugged into that input the panel goes dark and " +
            "recovers on its own.");

        if (!AnsiConsole.Confirm("Test an input now?", defaultValue: false))
            return new WizardAction.None();

        var value = AnsiConsole.Prompt(
            new SelectionPrompt<uint>()
                .Title("Which input?")
                .AddChoices(model.Current.Inputs)
                .UseConverter(input =>
                    $"{input.ToString(CultureInfo.InvariantCulture)}  " +
                    InputCatalog.NameFor(input)));

        return new WizardAction.ProbeInput(value);
    }

    private static WizardAction ReviewScreen(SetupModel model)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]All monitors answered.[/]");

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Monitor");
        table.AddColumn("Serial");

        for (var index = 0; index < model.Monitors.Count; index++)
        {
            var row = ReviewRow(model, index);
            table.AddRow(row.Alias, row.Serial);
        }

        AnsiConsole.Write(table);
        var sources = string.Join(", ", model.Sources);
        AnsiConsole.MarkupLineInterpolated($"Sources: {sources}");

        return AnsiConsole.Confirm("Save this configuration?")
            ? new WizardAction.Save()
            : new WizardAction.Apply(new Back());
    }
}
