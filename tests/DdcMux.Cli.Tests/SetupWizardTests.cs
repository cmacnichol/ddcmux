using DdcMux.Cli.Setup;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;
using Spectre.Console;
using Spectre.Console.Rendering;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Cli.Tests;

public sealed class SetupWizardTests
{
    private static SetupModel TwoPanels(FakeHardware hardware)
    {
        var model = SetupModel.Create(SetupWizard.Gather(hardware).Take(2).ToList(), "This PC");

        // Flow tests below isolate navigation and probe orchestration, so pre-answer both panels
        // explicitly. ContinueCannotSkipUnansweredInputs covers the rejection path.
        foreach (var value in model.UnansweredInputs) model.Apply(new LabelInput(value, null));
        model.Apply(new Next());
        foreach (var value in model.UnansweredInputs) model.Apply(new LabelInput(value, null));
        model.Apply(new Back());

        return model;
    }

    private static bool Run(
        FakeHardware hardware,
        SetupModel model,
        FakeIdentifier identifier,
        params WizardAction[] script) =>
        SetupWizard.Run(model, new ScriptedWizardIo(script), identifier, new InputProbe(hardware));

    [Fact]
    public void GatherRefreshesIdentityBeforeReadingEachPanelsFactsExactlyOnce()
    {
        // A capabilities fetch costs seconds. Fetching it twice per monitor doubles setup time.
        var hardware = FakeHardware.ThreeMonitorRig();
        foreach (var serial in new[] { "1002", "1001", "DEMO000001" })
            hardware.PanelBySerial(serial).Capabilities = "(vcp(60(0F 11 12)))";

        var gathered = SetupWizard.Gather(hardware);

        Assert.Equal(3, gathered.Count);
        Assert.Equal(10, hardware.EnumerateCalls);
        Assert.Equal(3, hardware.ReadCalls);
        Assert.Equal(3, hardware.CapabilitiesCalls);
        Assert.All(gathered, monitor => Assert.Equal([15u, 17u, 18u], monitor.Inputs));
    }

    [Fact]
    public void GatherUsesFreshTopologyAddressesForEveryHardwareFactAndPlacement()
    {
        var hardware = new MovingTopologyHardware();

        var monitor = Assert.Single(SetupWizard.Gather(hardware));

        Assert.Equal(4, hardware.EnumerateCalls);
        Assert.Equal([@"\\.\DISPLAY2"], hardware.ReadAddresses);
        Assert.Equal([@"\\.\DISPLAY3"], hardware.CapabilityAddresses);
        Assert.Equal(@"\\.\DISPLAY4", monitor.GdiName);
        Assert.Equal(new ScreenBounds(400, 0, 100, 100), monitor.Bounds);
    }

    [Fact]
    public void GatherFailsClosedWhenIdentityDisappearsBeforeAFactRead()
    {
        var hardware = new DisappearingTopologyHardware();

        var error = Assert.Throws<SetupException>(() => SetupWizard.Gather(hardware));

        Assert.Contains("no longer connected uniquely", error.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void GatherRecordsTheCurrentInputAsThisPcsInput()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var first = SetupWizard.Gather(hardware)
            .Single(monitor => monitor.Identity.EdidSerial == "1002");

        Assert.Equal(17u, first.CurrentInput);
    }

    [Fact]
    public void GatherWritesNothing()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        SetupWizard.Gather(hardware);

        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void TheWalkDoesNotRefetchCapabilities()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var callsAfterGather = hardware.CapabilitiesCalls;

        Run(
            hardware,
            model,
            new FakeIdentifier(),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.Equal(callsAfterGather, hardware.CapabilitiesCalls);
    }

    [Fact]
    public void AWalkThatReachesSaveReturnsTrue()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var identifier = new FakeIdentifier();

        var saved = Run(
            hardware,
            model,
            identifier,
            new WizardAction.Apply(new SetAlias("Desk")),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new SetAlias("Side")),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(saved);
        Assert.True(model.Complete);
    }

    [Fact]
    public void EachMonitorIsIdentifiedAsItComesUpAndReleasedWhenItLeaves()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var identifier = new FakeIdentifier();

        Run(
            hardware,
            model,
            identifier,
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.Equal([@"\\.\DISPLAY17", @"\\.\DISPLAY18"], identifier.Identified);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void GoingBackReIdentifiesTheEarlierMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var identifier = new FakeIdentifier();

        Run(
            hardware,
            model,
            identifier,
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Back()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.Equal(
            [@"\\.\DISPLAY17", @"\\.\DISPLAY18", @"\\.\DISPLAY17", @"\\.\DISPLAY18"],
            identifier.Identified);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void CancelReturnsFalseAndReleasesTheIdentifier()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();

        var saved = Run(hardware, TwoPanels(hardware), identifier, new WizardAction.Cancel());

        Assert.False(saved);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void ARejectedCommandIsReportedAndTheWalkContinues()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var io = new ScriptedWizardIo(
            new WizardAction.Apply(new SetAlias("   ")),
            new WizardAction.Apply(new SetAlias("Desk")),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(SetupWizard.Run(model, io, new FakeIdentifier(), new InputProbe(hardware)));
        Assert.Contains(
            io.Messages,
            message => message.Contains("blank", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Desk", model.ToConfig().Monitors[0].Alias);
    }

    [Fact]
    public void SavingBeforeTheWalkIsFinishedIsRefusedRatherThanWritingAHalfConfig()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(
            new WizardAction.Save(),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(SetupWizard.Run(
            TwoPanels(hardware), io, new FakeIdentifier(), new InputProbe(hardware)));
        Assert.Contains(
            io.Messages,
            message => message.Contains("Finish the walk", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ContinueCannotSkipUnansweredInputs()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = SetupModel.Create([SetupWizard.Gather(hardware)[0]], "This PC");
        var io = new ScriptedWizardIo(
            new WizardAction.Apply(new Next()),
            new WizardAction.Cancel());

        Assert.False(SetupWizard.Run(
            model, io, new FakeIdentifier(), new InputProbe(hardware)));
        Assert.Equal(0, model.Index);
        Assert.Contains(
            io.Messages,
            message => message.Contains("Still unanswered: 15, 16, 18", StringComparison.Ordinal));
    }

    [Fact]
    public void ProbingRunsAgainstTheCurrentMonitorAndReportsTheVerdict()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var io = new ScriptedWizardIo(
            new WizardAction.ProbeInput(18),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        SetupWizard.Run(model, io, new FakeIdentifier(), new InputProbe(hardware));

        var probe = Assert.Single(io.Probes);
        Assert.Equal(ProbeVerdict.Live, probe.Verdict);

        // The probe must leave the panel exactly as it found it.
        Assert.Equal(17u, hardware.PanelBySerial("1002").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void AProbeInvalidatesAndRecreatesTheActiveIdentificationMarker()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        var model = TwoPanels(hardware);
        var io = new ScriptedWizardIo(
            new WizardAction.ProbeInput(18),
            new WizardAction.Cancel());

        SetupWizard.Run(model, io, identifier, new InputProbe(hardware));

        Assert.Equal(
            [@"\\.\DISPLAY17", @"\\.\DISPLAY17"],
            identifier.Identified);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void WizardReportsWhetherVisualIdentificationIsActuallyActive()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(new WizardAction.Cancel());

        SetupWizard.Run(
            TwoPanels(hardware), io, NullIdentifier.Instance, new InputProbe(hardware));

        Assert.Equal([false], io.IdentificationStates);
    }

    [Fact]
    public void WizardReportsAnActiveMarkerOnlyWhenTheIdentifierConfirmsOne()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(new WizardAction.Cancel());

        SetupWizard.Run(
            TwoPanels(hardware), io, new FakeIdentifier(), new InputProbe(hardware));

        Assert.Equal([true], io.IdentificationStates);
    }

    [Fact]
    public void AManualInputActionAddsANonStandardValueToTheCurrentMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var io = new ScriptedWizardIo(
            new WizardAction.AddInput(27),
            new WizardAction.Cancel());

        SetupWizard.Run(model, io, new FakeIdentifier(), new InputProbe(hardware));

        Assert.Contains(27u, model.Current.Inputs);
        Assert.Equal(InputEvidence.ManualEntry, model.EvidenceFor(27));
    }

    [Fact]
    public void ProbingNeverTouchesMoreThanOneMonitor()
    {
        // Spec section 14: never test input switching on all monitors at once.
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(
            new WizardAction.ProbeInput(18),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        SetupWizard.Run(
            TwoPanels(hardware), io, new FakeIdentifier(), new InputProbe(hardware));

        var touched = hardware.WriteLog.Select(entry => entry.GdiName).Distinct();
        Assert.Single(touched);
    }

    [Fact]
    public void ADeadInputProbeIsReportedWithoutAbortingTheWalk()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);

        var io = new ScriptedWizardIo(
            new WizardAction.ProbeInput(18),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(SetupWizard.Run(
            TwoPanels(hardware), io, new FakeIdentifier(), new InputProbe(hardware)));
        Assert.Equal(ProbeVerdict.NoLiveSource, Assert.Single(io.Probes).Verdict);
    }

    [Fact]
    public void ProbingAnInvalidInputIsReportedRatherThanThrowing()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(
            new WizardAction.ProbeInput(99),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(SetupWizard.Run(
            TwoPanels(hardware), io, new FakeIdentifier(), new InputProbe(hardware)));
        Assert.Contains(
            io.Messages,
            message => message.Contains("not one this monitor reported", StringComparison.Ordinal));
    }

    [Fact]
    public void RunningOutOfScriptedActionsCancelsRatherThanLoopingForever()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Assert.False(SetupWizard.Run(
            TwoPanels(hardware),
            new ScriptedWizardIo(),
            new FakeIdentifier(),
            new InputProbe(hardware)));
    }

    [Fact]
    public void NoneReRendersWithoutChangingAnything()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var io = new ScriptedWizardIo(
            new WizardAction.None(),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        Assert.True(SetupWizard.Run(
            model, io, new FakeIdentifier(), new InputProbe(hardware)));

        Assert.Equal([0, 0, 1, 2], io.RenderedIndexes);
        Assert.Empty(io.Messages);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void APreviousIdentifierIsReleasedWhenTheNextIdentifyThrows()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new ThrowingOnSecondIdentifier();

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            SetupWizard.Run(
                TwoPanels(hardware),
                new ScriptedWizardIo(new WizardAction.Apply(new Next())),
                identifier,
                new InputProbe(hardware)));

        Assert.Same(identifier.Failure, thrown);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void AnUnconfirmedBrightnessRestoreIsReportedAndTheWalkKeepsItsAnswers()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = TwoPanels(hardware);
        var answers = model.UnansweredInputs
            .Select(value => (WizardAction)new WizardAction.Apply(new LabelInput(value, null)));
        var io = new ScriptedWizardIo(
            [.. answers, new WizardAction.Apply(new Next()), new WizardAction.Cancel()]);

        var saved = SetupWizard.Run(
            model, io, new UnrestorableIdentifier(), new InputProbe(hardware));

        Assert.False(saved);
        Assert.Equal(1, model.Index);

        // The first panel fails when it is released, the second as soon as it is identified.
        Assert.Equal(["release failed", "identify failed"], io.Messages);
    }

    [Fact]
    public void AnUnconfirmedBrightnessRestoreAtTheEndOfTheWalkIsReported()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new ScriptedWizardIo(new WizardAction.Cancel());

        Assert.False(SetupWizard.Run(
            TwoPanels(hardware), io, new UnrestorableIdentifier(), new InputProbe(hardware)));

        Assert.Equal(["release failed"], io.Messages);
    }

    [Fact]
    public void AThrowingNextReleasesTheIdentifierAndPropagates()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        var failure = new InvalidOperationException("input failed");
        var io = new DelegatingWizardIo(_ => throw failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            SetupWizard.Run(
                TwoPanels(hardware), io, identifier, new InputProbe(hardware)));

        Assert.Same(failure, thrown);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void AThrowingProbeReleasesTheIdentifierAndPropagates()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        var failure = new InvalidOperationException("probe failed");
        var io = new ScriptedWizardIo(new WizardAction.ProbeInput(18));

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            SetupWizard.Run(
                TwoPanels(hardware),
                io,
                identifier,
                new InputProbe(new ThrowingReadHardware(failure, hardware.Enumerate()))));

        Assert.Same(failure, thrown);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void AThrowingReportReleasesTheIdentifierAndPropagates()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        var failure = new InvalidOperationException("report failed");
        var io = new DelegatingWizardIo(
            _ => new WizardAction.Apply(new SetAlias(" ")),
            _ => throw failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            SetupWizard.Run(
                TwoPanels(hardware), io, identifier, new InputProbe(hardware)));

        Assert.Same(failure, thrown);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void AThrowingProbeReportReleasesTheIdentifierAndPropagates()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        var failure = new InvalidOperationException("probe report failed");
        var io = new DelegatingWizardIo(
            _ => new WizardAction.ProbeInput(17),
            reportProbe: _ => throw failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            SetupWizard.Run(
                TwoPanels(hardware), io, identifier, new InputProbe(hardware)));

        Assert.Same(failure, thrown);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void TypedSourceChoicesKeepSentinelTextSelectableAsACanonicalSource()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = SetupModel.Create(
            [SetupWizard.Gather(hardware)[0]],
            "(nothing connected)");
        var choices = ConsoleWizardIo.SourceChoices(model);

        var existing = Assert.Single(
            choices.OfType<ConsoleWizardIo.SourceChoice.Existing>());
        Assert.Single(choices.OfType<ConsoleWizardIo.SourceChoice.NothingConnected>());
        Assert.Single(choices.OfType<ConsoleWizardIo.SourceChoice.AddNewSource>());

        var action = Assert.IsType<WizardAction.Apply>(
            ConsoleWizardIo.ResolveSourceChoice(
                18,
                existing,
                () => throw new InvalidOperationException("must not ask for a label")));

        Assert.Equal(new LabelInput(18, 0), action.Command);
    }

    [Fact]
    public void AddingASourceDoesNotAssignItUntilALaterChoice()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var model = SetupModel.Create([SetupWizard.Gather(hardware)[0]], "This PC");
        var addNew = Assert.Single(
            ConsoleWizardIo.SourceChoices(model)
                .OfType<ConsoleWizardIo.SourceChoice.AddNewSource>());

        var addAction = Assert.IsType<WizardAction.Apply>(
            ConsoleWizardIo.ResolveSourceChoice(18, addNew, () => "Work laptop"));
        Assert.Equal(new AddSource("Work laptop"), addAction.Command);

        model.Apply(addAction.Command);
        var added = Assert.Single(
            ConsoleWizardIo.SourceChoices(model)
                .OfType<ConsoleWizardIo.SourceChoice.Existing>(),
            choice => choice.SourceIndex == 1);
        var labelAction = Assert.IsType<WizardAction.Apply>(
            ConsoleWizardIo.ResolveSourceChoice(
                18,
                added,
                () => throw new InvalidOperationException("must not ask for a label")));

        Assert.Equal(new LabelInput(18, 1), labelAction.Command);
    }

    [Fact]
    public void ConsoleTableCellsEscapeSourceAliasAndSerialMarkup()
    {
        var monitor = new SetupMonitor(
            new MonitorIdentity("S[1]", "M[red]", 1),
            @"\\.\DISPLAY1",
            new ScreenBounds(0, 0, 1920, 1080),
            true,
            [17u, 18u],
            17);
        var model = SetupModel.Create([monitor], "This [PC]");
        model.Apply(new SetAlias("Desk [red]"));
        model.Apply(new AddSource("Work [laptop]"));
        model.Apply(new LabelInput(18, 1));

        Assert.Equal(
            "This [[PC]] [green](this PC)[/]",
            ConsoleWizardIo.DeviceCell(model, 17));
        Assert.Equal("Work [[laptop]]", ConsoleWizardIo.DeviceCell(model, 18));

        var row = ConsoleWizardIo.ReviewRow(model, 0);
        Assert.Equal("Desk [[red]]", row.Alias);
        Assert.Equal("S[[1]]", row.Serial);

        var sourceChoice = Assert.Single(
            ConsoleWizardIo.SourceChoices(model)
                .OfType<ConsoleWizardIo.SourceChoice.Existing>(),
            choice => choice.SourceIndex == 1);
        Assert.Equal(
            "Work [[laptop]]",
            ConsoleWizardIo.SourceChoiceText(model, sourceChoice));
    }

    [Theory]
    [InlineData(InputEvidence.CapabilitiesString, "declared")]
    [InlineData(InputEvidence.MaximumValue, "inferred")]
    [InlineData(InputEvidence.StandardSet, "guessed")]
    [InlineData(InputEvidence.None, "guessed")]
    [InlineData(InputEvidence.ManualEntry, "entered")]
    [InlineData(InputEvidence.CurrentReading, "current")]
    public void InputEvidenceIsPresentedTruthfully(InputEvidence evidence, string expected)
    {
        Assert.Contains(
            expected,
            ConsoleWizardIo.InputEvidenceText(evidence),
            StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("27", 27u)]
    [InlineData("0x1B", 27u)]
    [InlineData("  27  ", 27u)]
    public void ManualInputParserAcceptsDecimalHexAndSurroundingWhitespace(
        string text,
        uint expected)
    {
        var accepted = ConsoleWizardIo.TryParseInputValue(text, out var value);

        Assert.True(accepted);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    public void ManualInputParserRejectsValuesOutsideTheMccsRange(string text)
    {
        Assert.False(ConsoleWizardIo.TryParseInputValue(text, out _));
    }

    [Fact]
    public void ThisPcNameDefaultEscapesOnlyItsDisplayedRepresentation()
    {
        const string suggested = "This [PC]";
        var prompt = ConsoleWizardIo.ThisPcNamePrompt(suggested);

        var (accepted, output) = AcceptDefault(prompt);

        Assert.Equal(suggested, accepted);
        var converter = Assert.IsType<Func<string, string>>(prompt.Converter);
        Assert.Equal("This [[PC]]", converter(suggested));
        Assert.Contains(suggested, output, StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorAliasDefaultEscapesOnlyItsDisplayedRepresentation()
    {
        const string alias = "Desk [1]";
        var prompt = ConsoleWizardIo.AliasPrompt(alias);

        var (accepted, output) = AcceptDefault(prompt);

        Assert.Equal(alias, accepted);
        var converter = Assert.IsType<Func<string, string>>(prompt.Converter);
        Assert.Equal("Desk [[1]]", converter(alias));
        Assert.Contains(alias, output, StringComparison.Ordinal);
    }

    private static (string Accepted, string Output) AcceptDefault(TextPrompt<string> prompt)
    {
        using var output = new StringWriter();
        var inner = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Interactive = InteractionSupport.Yes,
            Out = new AnsiConsoleOutput(output)
        });
        var accepted = prompt.Show(new EnterKeyConsole(inner));
        return (accepted, output.ToString());
    }

    private sealed class EnterKeyConsole(IAnsiConsole inner) : IAnsiConsole
    {
        public Profile Profile => inner.Profile;

        public IAnsiConsoleCursor Cursor => inner.Cursor;

        public IAnsiConsoleInput Input { get; } = new EnterKeyInput();

        public IExclusivityMode ExclusivityMode => inner.ExclusivityMode;

        public RenderPipeline Pipeline => inner.Pipeline;

        public void Clear(bool home) => inner.Clear(home);

        public void Write(IRenderable renderable) => inner.Write(renderable);

        public void WriteAnsi(Action<AnsiWriter> write) => inner.WriteAnsi(write);
    }

    private sealed class EnterKeyInput : IAnsiConsoleInput
    {
        private static readonly ConsoleKeyInfo Enter =
            new('\r', ConsoleKey.Enter, shift: false, alt: false, control: false);

        public bool IsKeyAvailable() => true;

        public ConsoleKeyInfo? ReadKey(bool intercept) => Enter;

        public Task<ConsoleKeyInfo?> ReadKeyAsync(
            bool intercept,
            CancellationToken cancellationToken) =>
            Task.FromResult<ConsoleKeyInfo?>(Enter);
    }

    private sealed class DelegatingWizardIo(
        Func<SetupModel, WizardAction> next,
        Action<string>? report = null,
        Action<ProbeResult>? reportProbe = null) : IWizardIo
    {
        public WizardAction Next(SetupModel model) => next(model);

        public void Report(string message) => report?.Invoke(message);

        public void ReportProbe(ProbeResult result) => reportProbe?.Invoke(result);

        public string AskThisPcName(string suggested) => suggested;
    }

    private sealed class UnrestorableIdentifier : IMonitorIdentifier
    {
        private bool _identified;

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
        {
            if (_identified)
                throw new BrightnessRestoreException("identify failed");

            _identified = true;
            return new Handle();
        }

        private sealed class Handle : IDisposable
        {
            public void Dispose() => throw new BrightnessRestoreException("release failed");
        }
    }

    private sealed class ThrowingOnSecondIdentifier : IMonitorIdentifier
    {
        private int _identifyCalls;

        public Exception Failure { get; } = new InvalidOperationException("identify failed");

        public int Active { get; private set; }

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
        {
            _identifyCalls++;
            if (_identifyCalls == 2)
                throw Failure;

            Active++;
            return new Handle(this);
        }

        private sealed class Handle(ThrowingOnSecondIdentifier owner) : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                owner.Active--;
            }
        }
    }

    private sealed class MovingTopologyHardware : IMonitorHardware
    {
        private static readonly MonitorIdentity Identity = new("SERIAL", "Panel", 1);

        public int EnumerateCalls { get; private set; }
        public List<string> ReadAddresses { get; } = [];
        public List<string> CapabilityAddresses { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            EnumerateCalls++;
            var gdiName = $@"\\.\DISPLAY{EnumerateCalls}";
            return
            [
                new(
                    Identity,
                    gdiName,
                    "Panel",
                    "path",
                    new ScreenBounds(EnumerateCalls * 100, 0, 100, 100),
                    false)
            ];
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadAddresses.Add(monitor.GdiName);
            return new VcpReading(code, true, 17, 18);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            ReadAddresses.AddRange(Enumerable.Repeat(monitor.GdiName, codes.Count));
            return codes.Select(code => new VcpReading(code, true, 17, 18)).ToArray();
        }

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            throw new InvalidOperationException("Gather must not write.");

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new InvalidOperationException("Gather uses the raw capabilities string.");

        public string? GetCapabilitiesString(MonitorRef monitor)
        {
            CapabilityAddresses.Add(monitor.GdiName);
            return "(vcp(60(0F 11 12)))";
        }
    }

    private sealed class DisappearingTopologyHardware : IMonitorHardware
    {
        private static readonly MonitorIdentity Identity = new("SERIAL", "Panel", 1);
        private int _enumerateCalls;

        public int ReadCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            _enumerateCalls++;
            return _enumerateCalls == 1
                ?
                [
                    new(
                        Identity,
                        @"\\.\DISPLAY1",
                        "Panel",
                        "path",
                        new ScreenBounds(0, 0, 100, 100),
                        false)
                ]
                : [];
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadCalls++;
            return new VcpReading(code, true, 17, 18);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            ReadCalls += codes.Count;
            return codes.Select(code => new VcpReading(code, true, 17, 18)).ToArray();
        }

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            throw new InvalidOperationException("Gather must not write.");

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new InvalidOperationException("Gather uses the raw capabilities string.");

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new InvalidOperationException("Capabilities must not be read.");
    }

    private sealed class ThrowingReadHardware(
        Exception failure,
        IReadOnlyList<DiscoveredMonitor> monitors) : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => monitors;

        public VcpReading Read(MonitorRef monitor, byte code) => throw failure;

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => throw failure;

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            throw new InvalidOperationException("Write must not be reached.");

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new InvalidOperationException("Capabilities must not be reached.");

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new InvalidOperationException("Capabilities must not be reached.");
    }
}
