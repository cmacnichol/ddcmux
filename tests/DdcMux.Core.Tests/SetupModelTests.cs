using DdcMux.Core;
using DdcMux.Core.Setup;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Core.Tests;

public sealed class SetupModelTests
{
    private static SetupMonitor Panel(string serial, int left, uint? current = 17, bool primary = false) =>
        new(new MonitorIdentity(serial, "Q27G2G4", 268), $@"\\.\DISPLAY{serial}",
            new ScreenBounds(left, 0, 1920, 1080), primary, [15u, 17u, 18u], current);

    private static DdcMuxConfig ExistingWithInputs(params (uint Value, string? Label)[] inputs) => new()
    {
        Sources = ["This PC", "Work laptop"],
        Monitors =
        [
            new MonitorConfig
            {
                Alias = "Desk", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = [.. inputs.Select(input => new InputMapping { Value = input.Value, Label = input.Label })]
            }
        ]
    };

    private static SetupModel TwoPanels() =>
        SetupModel.Create([Panel("1002", 0), Panel("1001", 1920)], "This PC");

    private static void AnswerCurrentAndAdvance(SetupModel model)
    {
        foreach (var value in model.Current.Inputs.Where(value => !model.IsAnswered(value)))
            model.Apply(new LabelInput(value, null));
        model.Apply(new Next());
    }

    [Fact]
    public void MonitorsAreHeldInDesktopOrder()
    {
        var model = SetupModel.Create([Panel("1001", 1920), Panel("1002", 0)], "This PC");

        Assert.Equal(["1002", "1001"], model.Monitors.Select(m => m.Identity.EdidSerial));
    }

    [Fact]
    public void DuplicateLiveSerialsAreRejectedBeforeASetupModelIsCreated()
    {
        var error = Assert.Throws<SetupException>(() =>
            SetupModel.Create([Panel("1002", 0), Panel("1002", 1920)], "This PC"));

        Assert.Contains("1002", error.Message, StringComparison.Ordinal);
        Assert.Contains("detected more than once", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankLiveSerialsAreRejectedBeforeASetupModelIsCreated(string serial)
    {
        var error = Assert.Throws<SetupException>(() =>
            SetupModel.Create([Panel(serial, 0)], "This PC"));

        Assert.Contains("serial", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("blank", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DuplicateSavedSerialsAreRejectedBeforeASetupModelIsCreated()
    {
        var existing = new DdcMuxConfig
        {
            Monitors =
            [
                new MonitorConfig { Alias = "Left", EdidSerial = "1002" },
                new MonitorConfig { Alias = "Right", EdidSerial = "1002" }
            ]
        };

        var error = Assert.Throws<SetupException>(() =>
            SetupModel.Create([Panel("1002", 0)], "This PC", existing));

        Assert.Contains("1002", error.Message, StringComparison.Ordinal);
        Assert.Contains("configured more than once", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankSavedSerialsAreRejectedBeforeASetupModelIsCreated(string serial)
    {
        var existing = new DdcMuxConfig
        {
            Monitors = [new MonitorConfig { Alias = "Offline", EdidSerial = serial }]
        };

        var error = Assert.Throws<SetupException>(() =>
            SetupModel.Create([Panel("1002", 0)], "This PC", existing));

        Assert.Contains("serial", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("blank", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OneLiveMonitorMayReplaceItsSingleSavedRecord()
    {
        var existing = new DdcMuxConfig
        {
            Monitors =
            [
                new MonitorConfig { Alias = "Desk", EdidSerial = "1002" }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.Equal("Desk", model.CurrentAlias);
    }

    [Fact]
    public void ThisPcIsSourceZero()
    {
        Assert.Equal("This PC", TwoPanels().Sources[0]);
    }

    [Fact]
    public void TheCurrentInputIsPreLabelledAsThisPcWithoutBeingAsked()
    {
        // Spec section 8: any panel answering over DDC/CI is by definition connected here, so its
        // current VCP 60 value is this PC's input. Only the other inputs need labels.
        var model = TwoPanels();

        Assert.Equal(0, model.LabelOf(17));
        Assert.True(model.IsAnswered(17));
        Assert.False(model.IsAnswered(15));
        Assert.False(model.IsAnswered(18));
    }

    [Fact]
    public void AnUnreadablePanelPreLabelsNothing()
    {
        var model = SetupModel.Create([Panel("1002", 0, current: null)], "This PC");

        Assert.All(model.Current.Inputs, value => Assert.False(model.IsAnswered(value)));
    }

    [Fact]
    public void AManualNonStandardMccsInputCanBeAddedLabelledAndPersisted()
    {
        var model = TwoPanels();
        model.AddInput(27);
        model.Apply(new AddSource("USB-C dock"));
        model.Apply(new LabelInput(27, 1));

        Assert.Contains(27u, model.Current.Inputs);
        Assert.Equal(InputEvidence.ManualEntry, model.EvidenceFor(27));
        Assert.Equal(1, model.LabelOf(27));

        AnswerCurrentAndAdvance(model);
        AnswerCurrentAndAdvance(model);

        var configured = model.ToConfig().FindBySerial("1002")!;
        Assert.Equal("USB-C dock", configured.LabelForInput(27));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(65536u)]
    public void AManualInputOutsideTheMccsValueRangeIsRejected(uint value)
    {
        var model = TwoPanels();

        Assert.Throws<SetupException>(() => model.AddInput(value));
        Assert.DoesNotContain(value, model.Current.Inputs);
    }

    [Fact]
    public void DiscoveryEvidenceSurvivesModelCreation()
    {
        var declared = Panel("1002", 0) with
        {
            Evidence = InputEvidence.CapabilitiesString
        };
        var model = SetupModel.Create([declared], "This PC");

        Assert.Equal(InputEvidence.CapabilitiesString, model.EvidenceFor(15));
        Assert.Equal(InputEvidence.CapabilitiesString, model.EvidenceFor(18));
    }

    [Fact]
    public void AliasesStartFromTheSuggestion()
    {
        Assert.Equal("Left", TwoPanels().CurrentAlias);
    }

    [Fact]
    public void SettingAnAliasReplacesTheSuggestion()
    {
        var model = TwoPanels();
        model.Apply(new SetAlias("Desk"));

        Assert.Equal("Desk", model.CurrentAlias);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankAliasIsRejected(string alias)
    {
        var model = TwoPanels();

        Assert.Throws<SetupException>(() => model.Apply(new SetAlias(alias)));
        Assert.Equal("Left", model.CurrentAlias);
    }

    [Fact]
    public void AnAliasAlreadyUsedByAnotherMonitorIsRejected()
    {
        // Two monitors sharing an alias is a doctor error and makes switch results fight. Reject
        // at the point of entry rather than writing a config doctor will condemn.
        var model = TwoPanels();
        AnswerCurrentAndAdvance(model);
        var second = model.CurrentAlias;

        Assert.Throws<SetupException>(() => model.Apply(new SetAlias("Left")));
        Assert.Equal(second, model.CurrentAlias);
    }

    [Fact]
    public void ReSettingTheSameMonitorsOwnAliasIsAllowed()
    {
        var model = TwoPanels();
        model.Apply(new SetAlias("Left"));

        Assert.Equal("Left", model.CurrentAlias);
    }

    [Fact]
    public void AnOfflineMonitorsAliasIsReservedFromNewMonitors()
    {
        var existing = new DdcMuxConfig
        {
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Left", EdidSerial = "OFFLINE", Model = "Panel", Uid = 999
                }
            ]
        };

        var model = SetupModel.Create(
            [Panel("1002", 0), Panel("1001", 1920)], "This PC", existing);

        Assert.NotEqual("Left", model.CurrentAlias);
        Assert.Throws<SetupException>(() => model.Apply(new SetAlias("Left")));
    }

    [Fact]
    public void AddingASourceAppendsItAndIsIdempotentCaseInsensitively()
    {
        var model = TwoPanels();
        model.Apply(new AddSource("Work laptop"));
        model.Apply(new AddSource("work LAPTOP"));

        Assert.Equal(["This PC", "Work laptop"], model.Sources);
        Assert.Equal(1, model.SourceIndex("WORK LAPTOP"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankSourceLabelIsRejected(string label)
    {
        var model = TwoPanels();

        Assert.Throws<SetupException>(() => model.Apply(new AddSource(label)));
        Assert.Single(model.Sources);
    }

    [Fact]
    public void LabellingAnInputStoresTheSourceIndex()
    {
        var model = TwoPanels();
        model.Apply(new AddSource("Work laptop"));
        model.Apply(new LabelInput(18, 1));

        Assert.Equal(1, model.LabelOf(18));
    }

    [Fact]
    public void LabellingAnInputNullMeansNothingIsAttached()
    {
        // Distinct from "not asked": the config records label:null, which doctor treats as known.
        var model = TwoPanels();
        model.Apply(new LabelInput(15, null));

        Assert.True(model.IsAnswered(15));
        Assert.Null(model.LabelOf(15));
    }

    [Fact]
    public void LabellingAnInputTheMonitorDoesNotHaveIsRejected()
    {
        Assert.Throws<SetupException>(() => TwoPanels().Apply(new LabelInput(99, 0)));
    }

    [Fact]
    public void LabellingWithAnIndexOutsideTheSourceListIsRejected()
    {
        var model = TwoPanels();

        Assert.Throws<SetupException>(() => model.Apply(new LabelInput(18, 7)));
        Assert.Throws<SetupException>(() => model.Apply(new LabelInput(18, -1)));
    }

    [Fact]
    public void NextAdvancesAndTheLastNextCompletes()
    {
        var model = TwoPanels();
        Assert.Equal(0, model.Index);

        AnswerCurrentAndAdvance(model);
        Assert.Equal(1, model.Index);
        Assert.False(model.Complete);

        AnswerCurrentAndAdvance(model);
        Assert.True(model.Complete);
    }

    [Fact]
    public void NextRejectsUnansweredInputsWithoutAdvancing()
    {
        var model = TwoPanels();

        var error = Assert.Throws<SetupException>(() => model.Apply(new Next()));

        Assert.Contains("15, 18", error.Message);
        Assert.Equal(0, model.Index);
        Assert.False(model.Complete);
    }

    [Fact]
    public void BackAtTheFirstMonitorIsANoOp()
    {
        var model = TwoPanels();
        model.Apply(new Back());

        Assert.Equal(0, model.Index);
    }

    [Fact]
    public void BackPreservesEveryAnswerAlreadyGiven()
    {
        var model = TwoPanels();
        model.Apply(new AddSource("Work laptop"));
        model.Apply(new SetAlias("Desk"));
        model.Apply(new LabelInput(18, 1));
        AnswerCurrentAndAdvance(model);
        model.Apply(new SetAlias("Side"));
        model.Apply(new Back());

        Assert.Equal("Desk", model.CurrentAlias);
        Assert.Equal(1, model.LabelOf(18));
        Assert.Equal(0, model.LabelOf(17));

        AnswerCurrentAndAdvance(model);
        Assert.Equal("Side", model.CurrentAlias);
    }

    [Fact]
    public void BackFromCompleteReturnsToTheLastMonitor()
    {
        var model = TwoPanels();
        AnswerCurrentAndAdvance(model);
        AnswerCurrentAndAdvance(model);
        Assert.True(model.Complete);

        model.Apply(new Back());

        Assert.False(model.Complete);
        Assert.Equal(1, model.Index);
    }

    [Fact]
    public void CommandsAfterCompletionOtherThanBackAreRejected()
    {
        var model = TwoPanels();
        AnswerCurrentAndAdvance(model);
        AnswerCurrentAndAdvance(model);

        Assert.Throws<SetupException>(() => model.Apply(new SetAlias("Late")));
    }

    [Fact]
    public void AnExistingConfigPreFillsAliasesAndLabels()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC", "Work laptop"],
            DesiredSource = "This PC",
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Desk", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                    Inputs = [new InputMapping { Value = 18, Label = "Work laptop" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.Equal("Desk", model.CurrentAlias);
        Assert.Equal(["This PC", "Work laptop"], model.Sources);
        Assert.Equal(1, model.LabelOf(18));
    }

    [Fact]
    public void AValidSavedLabelMissingFromSourcesIsAddedAndGetsAValidIndex()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Desk",
                    EdidSerial = "1002",
                    Inputs = [new InputMapping { Value = 18, Label = "  Dock  " }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.Equal(["This PC", "Dock"], model.Sources);
        Assert.True(model.IsAnswered(18));
        Assert.Equal(1, model.LabelOf(18));
    }

    [Fact]
    public void ABlankSavedLabelIsNotAddedOrTreatedAsAnAnswer()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Desk",
                    EdidSerial = "1002",
                    Inputs = [new InputMapping { Value = 18, Label = "   " }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.Equal(["This PC"], model.Sources);
        Assert.False(model.IsAnswered(18));
        Assert.Null(model.LabelOf(18));
    }

    [Fact]
    public void CurrentInputEvidenceOverridesAStaleSavedSource()
    {
        var existing = ExistingWithCurrentInputLabel("Work laptop");

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.True(model.IsAnswered(17));
        Assert.Equal(0, model.LabelOf(17));
    }

    [Fact]
    public void CurrentInputEvidenceOverridesAStaleSavedNothingAttachedAnswer()
    {
        var existing = ExistingWithCurrentInputLabel(null);

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.True(model.IsAnswered(17));
        Assert.Equal(0, model.LabelOf(17));
    }

    [Fact]
    public void MovingThisPcToAnotherInputAsksAgainAboutTheOldOne()
    {
        // Saved with this PC on 15; the cable is now on 17.
        var existing = ExistingWithInputs((15, "This PC"), (17, null), (18, "Work laptop"));

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);

        Assert.Equal(0, model.LabelOf(17));
        Assert.Equal([15u], model.UnansweredInputs);
        Assert.Equal(1, model.LabelOf(18));
    }

    [Fact]
    public void ASourceSavedOnTwoInputsIsAskedAboutAgainUnlessTheCurrentInputSettlesIt()
    {
        var existing = ExistingWithInputs((15, "This PC"), (17, "This PC"));

        var settled = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        var unsettled = SetupModel.Create([Panel("1002", 0, current: null)], "This PC", existing);

        Assert.Equal(0, settled.LabelOf(17));
        Assert.Equal([15u, 18u], settled.UnansweredInputs);
        Assert.Equal([15u, 17u, 18u], unsettled.UnansweredInputs);
    }

    [Fact]
    public void ChoosingASourceForAnotherInputMovesItRatherThanRepeatingIt()
    {
        var model = TwoPanels();
        model.Apply(new AddSource("Work laptop"));
        model.Apply(new LabelInput(18, 1));

        model.Apply(new LabelInput(15, 1));

        Assert.Equal(1, model.LabelOf(15));
        Assert.Equal([18u], model.UnansweredInputs);
        Assert.Throws<SetupException>(() => model.Apply(new Next()));
    }

    [Fact]
    public void SeveralInputsCanHaveNothingConnected()
    {
        var model = TwoPanels();
        model.Apply(new LabelInput(15, null));
        model.Apply(new LabelInput(18, null));

        Assert.Empty(model.UnansweredInputs);
    }

    [Fact]
    public void CreatingWithNoMonitorsIsCompleteImmediately()
    {
        var model = SetupModel.Create([], "This PC");

        Assert.True(model.Complete);
        Assert.Throws<SetupException>(() => _ = model.Current);
    }

    private static DdcMuxConfig ExistingWithCurrentInputLabel(string? label) =>
        new()
        {
            Sources = ["This PC", "Work laptop"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Desk",
                    EdidSerial = "1002",
                    Model = "Q27G2G4",
                    Uid = 268,
                    Inputs = [new InputMapping { Value = 17, Label = label }]
                }
            ]
        };
}
