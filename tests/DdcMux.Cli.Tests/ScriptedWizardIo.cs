using DdcMux.Cli.Setup;
using DdcMux.Core.Setup;

namespace DdcMux.Cli.Tests;

/// <summary>
/// Replays a fixed list of actions, then cancels. Cancelling on exhaustion means a test that
/// under-specifies its script fails fast instead of hanging.
/// </summary>
public sealed class ScriptedWizardIo(params WizardAction[] actions) : IWizardIo
{
    private readonly Queue<WizardAction> _actions = new(actions);
    private readonly List<string> _messages = [];
    private readonly List<ProbeResult> _probes = [];

    public IReadOnlyList<string> Messages => _messages;
    public IReadOnlyList<ProbeResult> Probes => _probes;
    public List<bool> IdentificationStates { get; } = [];

    /// <summary>What AskThisPcName returns.</summary>
    public string ThisPcName { get; set; } = "This PC";

    /// <summary>Every model state the wizard rendered, for asserting what the user was shown.</summary>
    public List<int> RenderedIndexes { get; } = [];

    public WizardAction Next(SetupModel model)
    {
        RenderedIndexes.Add(model.Index);
        return _actions.Count > 0 ? _actions.Dequeue() : new WizardAction.Cancel();
    }

    public void Report(string message) => _messages.Add(message);

    public void ReportProbe(ProbeResult result) => _probes.Add(result);

    public void SetIdentificationActive(bool active) => IdentificationStates.Add(active);

    public string AskThisPcName(string suggested) => ThisPcName;
}
