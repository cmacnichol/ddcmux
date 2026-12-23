using DdcMux.Core;
using DdcMux.Core.Setup;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Core.Tests;

public sealed class SetupModelConfigTests
{
    private static SetupMonitor Panel(string serial, int left, uint? current = 17) =>
        new(new MonitorIdentity(serial, "Q27G2G4", 268), $@"\\.\DISPLAY{serial}",
            new ScreenBounds(left, 0, 1920, 1080), false, [15u, 17u, 18u], current);

    private static void AnswerCurrentAndAdvance(SetupModel model)
    {
        foreach (var value in model.Current.Inputs.Where(value => !model.IsAnswered(value)))
            model.Apply(new LabelInput(value, null));
        model.Apply(new Next());
    }

    /// <summary>A complete two-monitor walk, the way a user would do it.</summary>
    private static SetupModel CompletedWalk()
    {
        var model = SetupModel.Create([Panel("1002", 0), Panel("1001", 1920)], "This PC");

        model.Apply(new AddSource("Work laptop"));
        model.Apply(new SetAlias("Desk"));
        model.Apply(new LabelInput(18, model.SourceIndex("Work laptop")));
        model.Apply(new LabelInput(15, null));
        AnswerCurrentAndAdvance(model);

        model.Apply(new SetAlias("Side"));
        model.Apply(new LabelInput(18, model.SourceIndex("Work laptop")));
        model.Apply(new LabelInput(15, null));
        AnswerCurrentAndAdvance(model);

        return model;
    }

    [Fact]
    public void EmitsSchemaVersionThree()
    {
        Assert.Equal(3, CompletedWalk().ToConfig().SchemaVersion);
    }

    [Fact]
    public void EmitsTheCanonicalSourceList()
    {
        Assert.Equal(["This PC", "Work laptop"], CompletedWalk().ToConfig().Sources);
    }

    [Fact]
    public void EmitsOneMonitorPerPanelInDesktopOrder()
    {
        var config = CompletedWalk().ToConfig();

        Assert.Equal(["Desk", "Side"], config.Monitors.Select(m => m.Alias));
        Assert.Equal(["1002", "1001"], config.Monitors.Select(m => m.EdidSerial));
    }

    [Fact]
    public void EmitsEveryDiscoveredInputWithItsLabel()
    {
        var desk = CompletedWalk().ToConfig().FindByAlias("Desk")!;

        Assert.Equal([15u, 17u, 18u], desk.Inputs.Select(i => i.Value));
        Assert.Null(desk.LabelForInput(15));
        Assert.Equal("This PC", desk.LabelForInput(17));
        Assert.Equal("Work laptop", desk.LabelForInput(18));
    }

    [Fact]
    public void CarriesIdentityAcrossUnchanged()
    {
        var desk = CompletedWalk().ToConfig().FindByAlias("Desk")!;

        Assert.Equal("1002", desk.EdidSerial);
        Assert.Equal("Q27G2G4", desk.Model);
        Assert.Equal(268u, desk.Uid);
    }

    [Fact]
    public void TheEmittedConfigSatisfiesTheSourceLabelInvariant()
    {
        var config = CompletedWalk().ToConfig();

        foreach (var monitor in config.Monitors)
            foreach (var input in monitor.Inputs)
                if (input.Label is not null)
                    Assert.Contains(config.Sources, s =>
                        string.Equals(s, input.Label, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void APoweredOffMonitorInTheExistingConfigIsKeptNotDeleted()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC", "Work laptop"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Asleep", EdidSerial = "OFFLINE1", Model = "Q27G2G4", Uid = 999,
                    Inputs = [new InputMapping { Value = 17, Label = "This PC" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        var config = model.ToConfig(existing);

        Assert.NotNull(config.FindBySerial("OFFLINE1"));
        Assert.Equal("Asleep", config.FindBySerial("OFFLINE1")!.Alias);
        Assert.NotNull(config.FindByAlias("Desk"));
    }

    [Fact]
    public void CreationTimeBaselineIsUsedWhenToConfigArgumentIsOmitted()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Asleep",
                    EdidSerial = "OFFLINE1",
                    Model = "Q27G2G4",
                    Uid = 999,
                    Inputs = [new InputMapping { Value = 18, Label = "Games console" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        var config = model.ToConfig();
        var asleep = Assert.Single(
            config.Monitors,
            monitor => string.Equals(
                monitor.EdidSerial,
                "OFFLINE1",
                StringComparison.OrdinalIgnoreCase));

        Assert.Equal("Asleep", asleep.Alias);
        Assert.Equal("Games console", asleep.LabelForInput(18));
        Assert.Contains("Games console", config.Sources);
    }

    [Fact]
    public void AConfigOtherThanTheCreationTimeBaselineIsRejected()
    {
        var existing = new DdcMuxConfig { Sources = ["This PC"] };
        var different = new DdcMuxConfig { Sources = ["This PC"] };
        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        Assert.Throws<SetupException>(() => model.ToConfig(different));
    }

    [Fact]
    public void AConfigArgumentIsRejectedWhenTheModelWasCreatedWithoutOne()
    {
        var model = SetupModel.Create([Panel("1002", 0)], "This PC");
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        Assert.Throws<SetupException>(() => model.ToConfig(new DdcMuxConfig()));
    }

    [Fact]
    public void BaselineAndEmittedRetainedEntriesAreDeeplyIsolated()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC", "Games console"],
            DesiredSource = "Games console",
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Asleep",
                    EdidSerial = "OFFLINE1",
                    Model = "Q27G2G4",
                    Uid = 999,
                    Inputs = [new InputMapping { Value = 18, Label = "Games console" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        existing.Sources[1] = "Changed source";
        existing.DesiredSource = "Changed source";
        existing.Monitors[0].Alias = "Changed original";
        existing.Monitors[0].Inputs[0].Label = "Changed label";

        var emitted = model.ToConfig(existing);
        var retained = Assert.Single(
            emitted.Monitors,
            monitor => string.Equals(
                monitor.EdidSerial,
                "OFFLINE1",
                StringComparison.OrdinalIgnoreCase));

        Assert.Equal(["This PC", "Games console"], emitted.Sources);
        Assert.Equal("Games console", emitted.DesiredSource);
        Assert.Equal("Asleep", retained.Alias);
        Assert.Equal("Games console", retained.LabelForInput(18));

        retained.Alias = "Changed emitted";
        retained.Inputs[0].Label = "Changed emitted label";

        Assert.Equal("Changed original", existing.Monitors[0].Alias);
        Assert.Equal("Changed label", existing.Monitors[0].Inputs[0].Label);

        var emittedAgain = model.ToConfig();
        var retainedAgain = Assert.Single(
            emittedAgain.Monitors,
            monitor => string.Equals(
                monitor.EdidSerial,
                "OFFLINE1",
                StringComparison.OrdinalIgnoreCase));

        Assert.Equal("Asleep", retainedAgain.Alias);
        Assert.Equal("Games console", retainedAgain.LabelForInput(18));
    }

    [Fact]
    public void AnAbsentMonitorsLabelsStayDeclaredInSources()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC", "Games console"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Asleep", EdidSerial = "OFFLINE1", Model = "Q27G2G4", Uid = 999,
                    Inputs = [new InputMapping { Value = 18, Label = "Games console" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        Assert.Contains("Games console", model.ToConfig(existing).Sources);
    }

    [Fact]
    public void APresentMonitorReplacesItsOldEntryRatherThanDuplicating()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "OldName", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                    Inputs = [new InputMapping { Value = 17, Label = "This PC" }]
                }
            ]
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("NewName"));
        AnswerCurrentAndAdvance(model);

        var config = model.ToConfig(existing);

        Assert.Single(config.Monitors);
        Assert.Equal("NewName", config.Monitors[0].Alias);
    }

    [Fact]
    public void DuplicateSavedEdidSerialsAreRejectedBeforeTheWalkCaseInsensitively()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Asleep",
                    EdidSerial = "OFFLINE1",
                    Model = "Q27G2G4",
                    Uid = 999
                },
                new MonitorConfig
                {
                    Alias = "Spare",
                    EdidSerial = "offline1",
                    Model = "Q27G2G4",
                    Uid = 1000
                }
            ]
        };

        Assert.Throws<SetupException>(() =>
            SetupModel.Create([Panel("1002", 0)], "This PC", existing));
    }

    [Fact]
    public void DesiredSourceIsCarriedOverWhenItIsStillAValidLabel()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC", "Work laptop"],
            DesiredSource = "Work laptop"
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        Assert.Equal("Work laptop", model.ToConfig(existing).DesiredSource);
    }

    [Fact]
    public void DesiredSourceIsDroppedWhenTheLabelNoLongerExists()
    {
        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            DesiredSource = "Retired console"
        };

        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        model.Apply(new SetAlias("Desk"));
        AnswerCurrentAndAdvance(model);

        Assert.Null(model.ToConfig(existing).DesiredSource);
    }

    [Fact]
    public void AnIncompleteWalkCannotProduceAConfig()
    {
        var model = SetupModel.Create([Panel("1002", 0)], "This PC");

        Assert.Throws<SetupException>(() => model.ToConfig());
    }

    [Fact]
    public void RoundTripsThroughTheAotJsonContext()
    {
        var config = CompletedWalk().ToConfig();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");

        try
        {
            ConfigStore.Save(config, path);
            var reloaded = ConfigStore.Load(path);

            Assert.Equal(3, reloaded.SchemaVersion);
            Assert.Equal(config.Sources, reloaded.Sources);
            Assert.Equal("Work laptop", reloaded.FindByAlias("Desk")!.LabelForInput(18));
            Assert.Null(reloaded.FindByAlias("Desk")!.LabelForInput(15));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PreservesSchemaFourSettingsProfilesThroughSetupWithDeepCopies()
    {
        var existing = new DdcMuxConfig
        {
            SchemaVersion = 4,
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Desk", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                    Inputs = [new InputMapping { Value = 17, Label = "This PC" }]
                }
            ],
            SettingsProfiles =
            [
                new SettingsProfileConfig
                {
                    Name = "Night",
                    Monitors =
                    [
                        new MonitorSettingsConfig
                        {
                            EdidSerial = "1002",
                            Settings =
                            [
                                new SettingValueConfig { Name = "brightness", Value = 12 }
                            ]
                        }
                    ]
                }
            ]
        };
        var model = SetupModel.Create([Panel("1002", 0)], "This PC", existing);
        AnswerCurrentAndAdvance(model);
        existing.SettingsProfiles[0].Monitors[0].Settings[0].Value = 88;

        var emitted = model.ToConfig(existing);

        Assert.Equal(4, emitted.SchemaVersion);
        SettingsConfigValidator.Validate(emitted);
        var emittedSetting = Assert.Single(emitted.SettingsProfiles)
            .Monitors.Single().Settings.Single();
        Assert.Equal(12u, emittedSetting.Value);

        emittedSetting.Value = 44;
        Assert.Equal(88u, existing.SettingsProfiles[0].Monitors[0].Settings[0].Value);
    }
}
