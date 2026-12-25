namespace DdcMux.Core.Setup;

/// <summary>
/// One monitor as the wizard sees it: identity plus the two hardware facts gathered before the
/// walk begins - the inputs it appears to have, and the input it is showing right now.
/// CurrentInput is null when the panel did not answer.
/// </summary>
public sealed record SetupMonitor(
    MonitorIdentity Identity,
    string GdiName,
    ScreenBounds? Bounds,
    bool Primary,
    IReadOnlyList<uint> Inputs,
    uint? CurrentInput,
    InputEvidence Evidence = InputEvidence.None);

/// <summary>
/// Every state change the wizard can make. Keeping these as data rather than method calls is what
/// lets a whole walk be written as a list in a test, with no console and no hardware.
/// </summary>
public abstract record SetupCommand
{
    public sealed record SetAlias(string Alias) : SetupCommand;

    /// <summary>Adds a label to the canonical source list, or returns silently if it is there.</summary>
    public sealed record AddSource(string Label) : SetupCommand;

    /// <summary>
    /// Assigns an input to a source by INDEX into SetupModel.Sources. A null index records that
    /// the input exists but carries nothing, deliberately different from not knowing.
    ///
    /// Indices rather than strings because spec section 8 makes the identical label string across
    /// monitors a correctness requirement: "Work laptop" and "work laptop" would split a switch.
    ///
    /// A source is on at most one input per monitor, so this clears any other input that had it.
    /// </summary>
    public sealed record LabelInput(uint Value, int? SourceIndex) : SetupCommand;

    public sealed record Next : SetupCommand;

    public sealed record Back : SetupCommand;
}

/// <summary>A command the model refused. The wizard shows the message and re-prompts.</summary>
public sealed class SetupException(string message) : Exception(message);
