using DdcMux.Core.Setup;
using CoreSetupCommand = DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Cli.Setup;

/// <summary>What the user asked the wizard to do next.</summary>
public abstract record WizardAction
{
    /// <summary>Change the model. The wizard reports and swallows a SetupException.</summary>
    public sealed record Apply(CoreSetupCommand Command) : WizardAction;

    /// <summary>Switch the current monitor to this input briefly, then put it back.</summary>
    public sealed record ProbeInput(uint Value) : WizardAction;

    /// <summary>Add a user-supplied MCCS input-select value to the current monitor.</summary>
    public sealed record AddInput(uint Value) : WizardAction;

    /// <summary>Finish and write the config. Refused while the walk is unfinished.</summary>
    public sealed record Save : WizardAction;

    /// <summary>Abandon without writing anything.</summary>
    public sealed record Cancel : WizardAction;

    /// <summary>The user backed out of a prompt. Re-render and ask again, changing nothing.</summary>
    public sealed record None : WizardAction;
}

/// <summary>
/// Everything the wizard needs from a human. One interaction per Next() call, so a whole walk is a
/// list in a test - no console, no hardware, no timing.
/// </summary>
public interface IWizardIo
{
    /// <summary>Renders the current state and returns the user's next action.</summary>
    WizardAction Next(SetupModel model);

    /// <summary>A rejected command or other message the user must see.</summary>
    void Report(string message);

    void ReportProbe(ProbeResult result);

    /// <summary>
    /// Supplies the status of the current visual marker. The default keeps non-console test and
    /// integration front ends source-compatible while allowing truthful presentation.
    /// </summary>
    void SetIdentificationActive(bool active) { }

    /// <summary>Asked once, before the walk: what this computer should be called.</summary>
    string AskThisPcName(string suggested);
}
