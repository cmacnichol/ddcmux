using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class SwitchPlannerTests
{
    /// <summary>The reference machine's map after migrating Work/Home.</summary>
    private static DdcMuxConfig RigConfig() => new()
    {
        Sources = { "Home", "Work" },
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new() { Value = 17, Label = "Home" }, new() { Value = 18, Label = "Work" } } },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
                Inputs = { new() { Value = 15, Label = "Home" }, new() { Value = 18, Label = "Work" } } },
            new MonitorConfig { Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256,
                Inputs = { new() { Value = 15, Label = "Home" }, new() { Value = 17, Label = "Work" } } }
        }
    };

    private static SwitchPlanner PlannerFor(FakeHardware hw, DdcMuxConfig? cfg = null)
    {
        cfg ??= RigConfig();
        return new SwitchPlanner(new MonitorResolver(hw, cfg), cfg);
    }

    [Fact]
    public void PlansOneWritePerMonitorHavingTheSource()
    {
        var plan = PlannerFor(FakeHardware.ThreeMonitorRig()).PlanSource("Work");

        Assert.Equal(3, plan.Writes.Count);
        Assert.All(plan.Writes, w => Assert.Equal(VcpCode.InputSelect, w.Code));
        Assert.Equal(18u, plan.Writes.Single(w => w.Alias == "TopLeft").Target);
        Assert.Equal(18u, plan.Writes.Single(w => w.Alias == "TopRight").Target);
        Assert.Equal(17u, plan.Writes.Single(w => w.Alias == "Main").Target);
    }

    [Fact]
    public void PerformsNoHardwareReadsWhilePlanning()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        PlannerFor(hw).PlanSource("Work");

        Assert.Equal(0, hw.ReadCalls);   // writing 60 to its current value is a no-op; no read needed
        Assert.Equal(0, hw.WriteCalls);
    }

    [Fact]
    public void CurrentValueIsUnknownBecausePlanningDoesNotRead()
    {
        var plan = PlannerFor(FakeHardware.ThreeMonitorRig()).PlanSource("Work");
        Assert.All(plan.Writes, w => Assert.Null(w.CurrentValue));
    }

    [Fact]
    public void CarriesTheLiveGdiNameNotTheStoredOne()
    {
        var plan = PlannerFor(FakeHardware.ThreeMonitorRig()).PlanSource("Work");
        Assert.Equal(@"\\.\DISPLAY17", plan.Writes.Single(w => w.Alias == "TopLeft").GdiName);
    }

    [Fact]
    public void LeavesMonitorsWithoutTheSourceAlone()
    {
        var cfg = RigConfig();
        cfg.Sources.Add("Console");
        // Only TopLeft has a Console input.
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 16, Label = "Console" });

        var plan = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).PlanSource("Console");

        Assert.Single(plan.Writes);
        Assert.Equal("TopLeft", plan.Writes[0].Alias);
        Assert.Equal(2, plan.SkippedNoSource.Count);
        Assert.Contains("TopRight", plan.SkippedNoSource);
        Assert.Contains("Main", plan.SkippedNoSource);
    }

    [Fact]
    public void ReportsConfiguredMonitorsThatAreNotConnected()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").Absent = true;

        var plan = PlannerFor(hw).PlanSource("Work");

        Assert.Equal(2, plan.Writes.Count);
        Assert.Contains("TopRight", plan.AbsentAliases);
        Assert.DoesNotContain(plan.Writes, w => w.Alias == "TopRight");
    }

    [Fact]
    public void DetectsTwoAliasesResolvingToOnePanel()
    {
        // The exact v1 failure: aliases collapsed onto a single monitor with conflicting targets.
        var cfg = RigConfig();
        cfg.Monitors.Add(new MonitorConfig
        {
            Alias = "Duplicate", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 15, Label = "Work" } }
        });

        var plan = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).PlanSource("Work");

        Assert.NotEmpty(plan.Collisions);
        Assert.Contains(plan.Collisions, c =>
            c.Detail.Contains("TopLeft", StringComparison.Ordinal) &&
            c.Detail.Contains("Duplicate", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Writes, write => write.Alias == "Duplicate");
    }

    [Fact]
    public void CollisionRecordsIdentifyEveryAliasExcludedFromWrites()
    {
        var cfg = RigConfig();
        cfg.Monitors.Add(new MonitorConfig
        {
            Alias = "DuplicateA", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 15, Label = "Work" } }
        });
        cfg.Monitors.Add(new MonitorConfig
        {
            Alias = "DuplicateB", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 16, Label = "Work" } }
        });

        var plan = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).PlanSource("Work");

        Assert.Equal(2, plan.Collisions.Count);
        Assert.DoesNotContain(plan.Writes, write =>
            write.Alias is "DuplicateA" or "DuplicateB");

        foreach (var expectedAlias in new[] { "DuplicateA", "DuplicateB" })
        {
            var collision = Assert.Single(
                plan.Collisions,
                candidate => string.Equals(candidate.Alias, expectedAlias, StringComparison.Ordinal));

            Assert.Equal("TopLeft", collision.ConflictingAlias);
            Assert.NotEmpty(collision.Detail);
        }
    }

    [Fact]
    public void ThrowsOnUnknownSourceListingWhatExists()
    {
        var ex = Assert.Throws<SwitchPlanException>(
            () => PlannerFor(FakeHardware.ThreeMonitorRig()).PlanSource("Nintendo"));

        Assert.Contains("Nintendo", ex.Message);
        Assert.Contains("Home", ex.Message);
        Assert.Contains("Work", ex.Message);
    }

    [Fact]
    public void PlansEveryConfiguredAliasAsNotMappedWhenADeclaredSourceIsMappedNowhere()
    {
        var cfg = RigConfig();
        cfg.Sources.Add("Orphan");   // declared but mapped nowhere

        var plan = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).PlanSource("Orphan");

        Assert.Empty(plan.Writes);
        Assert.Empty(plan.AbsentAliases);
        Assert.Equal(cfg.Monitors.Select(monitor => monitor.Alias).Order(), plan.SkippedNoSource.Order());
    }

    [Fact]
    public void ThrowsWhenADeclaredSourceHasNoConfiguredMonitors()
    {
        var config = new DdcMuxConfig { Sources = { "Work" } };

        var exception = Assert.Throws<SwitchPlanException>(
            () => PlannerFor(FakeHardware.ThreeMonitorRig(), config).PlanSource("Work"));

        Assert.Contains("No monitors are configured", exception.Message);
    }

    [Fact]
    public void MatchesSourceLabelsCaseInsensitively()
    {
        var plan = PlannerFor(FakeHardware.ThreeMonitorRig()).PlanSource("work");
        Assert.Equal(3, plan.Writes.Count);
        Assert.Equal("Work", plan.SourceLabel);   // normalised to the declared spelling
    }

    [Fact]
    public void IdentifiesTheActiveSourceFromReadings()
    {
        var cfg = RigConfig();
        var planner = new SwitchPlanner(new MonitorResolver(FakeHardware.ThreeMonitorRig(), cfg), cfg);

        // The rig sits on Home: TopLeft=17, TopRight=15, Main=15.
        var home = new Dictionary<string, uint> { ["1002"] = 17, ["1001"] = 15, ["DEMO000001"] = 15 };
        Assert.Equal("Home", planner.ActiveSource(home));

        var work = new Dictionary<string, uint> { ["1002"] = 18, ["1001"] = 18, ["DEMO000001"] = 17 };
        Assert.Equal("Work", planner.ActiveSource(work));

        // Mixed state matches no source.
        var mixed = new Dictionary<string, uint> { ["1002"] = 17, ["1001"] = 18, ["DEMO000001"] = 15 };
        Assert.Null(planner.ActiveSource(mixed));
    }

    [Fact]
    public void ActiveSourceIgnoresMonitorsWithNoReading()
    {
        // A powered-off panel must not prevent recognising the active source.
        var cfg = RigConfig();
        var planner = new SwitchPlanner(new MonitorResolver(FakeHardware.ThreeMonitorRig(), cfg), cfg);

        var partial = new Dictionary<string, uint> { ["1002"] = 17, ["1001"] = 15 };
        Assert.Equal("Home", planner.ActiveSource(partial));
    }

    [Theory]
    [InlineData("Home", "Work")]
    [InlineData("Work", "Home")]
    public void NextSourceAdvancesAndWrapsForTwoSources(string active, string expected)
    {
        Assert.Equal(expected, PlannerFor(FakeHardware.ThreeMonitorRig()).NextSource(active));
    }

    [Fact]
    public void NextSourceAdvancesAndWrapsForThreeSources()
    {
        var cfg = RigConfig();
        cfg.Sources.Add("Console");
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 15, Label = "Console" });
        var planner = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg);

        Assert.Equal("Console", planner.NextSource("Work"));
        Assert.Equal("Home", planner.NextSource("Console"));
    }

    [Fact]
    public void NextSourceSkipsASourceThatIsOnNoInput()
    {
        var cfg = RigConfig();
        cfg.Sources.Insert(0, "Leftover");
        cfg.Sources.Insert(2, "Typo");
        var planner = PlannerFor(FakeHardware.ThreeMonitorRig(), cfg);

        Assert.Equal("Work", planner.NextSource("Home"));
        Assert.Equal("Home", planner.NextSource("Work"));
        Assert.Equal("Home", planner.NextSource(null));
    }

    [Fact]
    public void NextSourceSkipsASourceOnlyADisconnectedMonitorHas()
    {
        var cfg = RigConfig();
        cfg.Sources.Insert(1, "Console");
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 15, Label = "Console" });
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").Absent = true;

        Assert.Equal("Work", PlannerFor(hardware, cfg).NextSource("Home"));

        hardware.PanelBySerial("1002").Absent = false;
        Assert.Equal("Console", PlannerFor(hardware, cfg).NextSource("Home"));
    }

    [Fact]
    public void NextSourceStillNamesAMappedSourceWhenNoMonitorIsConnected()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        foreach (var serial in new[] { "1002", "1001", "DEMO000001" })
            hardware.PanelBySerial(serial).Absent = true;
        var cfg = RigConfig();
        cfg.Sources.Insert(0, "Leftover");

        Assert.Equal("Home", PlannerFor(hardware, cfg).NextSource(null));
    }

    [Fact]
    public void NextSourceRejectsAConfigurationWithNoSourceOnAnyInput()
    {
        var cfg = RigConfig();
        foreach (var monitor in cfg.Monitors) monitor.Inputs.Clear();

        var ex = Assert.Throws<SwitchPlanException>(
            () => PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).NextSource("Home"));

        Assert.Contains("ddcmux setup", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Not configured")]
    public void NextSourceDefaultsToFirstForNoOrUnknownActiveSource(string? active)
    {
        Assert.Equal("Home", PlannerFor(FakeHardware.ThreeMonitorRig()).NextSource(active));
    }

    [Fact]
    public void NextSourceRejectsAnEmptyConfiguration()
    {
        var ex = Assert.Throws<SwitchPlanException>(
            () => PlannerFor(FakeHardware.ThreeMonitorRig(), new DdcMuxConfig()).NextSource(null));

        Assert.Contains("No sources are configured", ex.Message);
    }

    [Fact]
    public void NextSourceReturnsTheOnlyConfiguredSource()
    {
        var cfg = RigConfig();
        cfg.Sources.Remove("Work");

        Assert.Equal("Home", PlannerFor(FakeHardware.ThreeMonitorRig(), cfg).NextSource("Home"));
    }

    [Fact]
    public void LeavesPanelsSharingASerialUnwrittenAndStillPlansTheOthers()
    {
        var hw = FakeHardware.ThreeMonitorRig().Add(new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("DEMO000001", "Other", 900),
            GdiName = @"\\.\DISPLAY99"
        });

        var plan = PlannerFor(hw).PlanSource("Work");

        Assert.Equal(["TopLeft", "TopRight"], plan.Writes.Select(write => write.Alias));
        Assert.Equal("Main", Assert.Single(plan.Ambiguous).Alias);
        Assert.Empty(plan.AbsentAliases);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());
        var main = report.Results.Single(result => result.Alias == "Main");
        Assert.Equal(SwitchOutcome.Failed, main.Outcome);
        Assert.Contains("will not guess", main.Detail);
        Assert.True(report.AnyFailed);
        Assert.DoesNotContain(hw.WriteLog, write => write.GdiName is @"\\.\DISPLAY19" or @"\\.\DISPLAY99");
    }
}
