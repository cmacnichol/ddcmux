using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class SwitchExecutorTests
{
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

    private static (SwitchPlan Plan, FakeHardware Hw) PlanWork(FakeHardware? hw = null)
    {
        hw ??= FakeHardware.ThreeMonitorRig();
        var cfg = RigConfig();
        var plan = new SwitchPlanner(new MonitorResolver(hw, cfg), cfg).PlanSource("Work");
        return (plan, hw);
    }

    [Fact]
    public void AppliesAndVerifiesEveryMonitor()
    {
        var (plan, hw) = PlanWork();

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        Assert.Equal(3, report.Results.Count);
        Assert.All(report.Results, r => Assert.Equal(SwitchOutcome.Applied, r.Outcome));
        Assert.False(report.AnyFailed);
        Assert.False(report.AnyWarned);

        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
        Assert.Equal(18u, hw.PanelBySerial("1001").Values[VcpCode.InputSelect]);
        Assert.Equal(17u, hw.PanelBySerial("DEMO000001").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void ReEnumeratesBeforeVerifying()
    {
        var (plan, hw) = PlanWork();
        var beforeExecute = hw.EnumerateCalls;

        new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        Assert.True(hw.EnumerateCalls > beforeExecute,
            "verification must re-enumerate rather than reuse handles from before the write");
    }

    [Fact]
    public void WritesNothingAndReportsAlreadyCorrectWhenSkipUnchangedIsSet()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var cfg = RigConfig();
        var plan = new SwitchPlanner(new MonitorResolver(hw, cfg), cfg).PlanSource("Home");

        var report = new SwitchExecutor(hw).Execute(
            plan, new ExecuteOptions(SkipUnchanged: true));

        Assert.All(report.Results, r => Assert.Equal(SwitchOutcome.AlreadyCorrect, r.Outcome));
        Assert.Equal(0, hw.WriteCalls);
    }

    [Fact]
    public void ReconcileReportsAlreadyCorrectRowsBeforeExecutedRowsInPreReadOrder()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").Values[VcpCode.InputSelect] = 18;
        var cfg = RigConfig();
        var plan = new SwitchPlanner(new MonitorResolver(hw, cfg), cfg).PlanSource("Home");

        var report = new SwitchExecutor(hw).Execute(
            plan, new ExecuteOptions(SkipUnchanged: true));

        Assert.Equal(
            ["TopLeft", "Main", "TopRight"],
            report.Results.Select(result => result.Alias));
        Assert.Equal(
            [SwitchOutcome.AlreadyCorrect, SwitchOutcome.AlreadyCorrect, SwitchOutcome.Applied],
            report.Results.Select(result => result.Outcome));
        Assert.Equal(1, hw.WriteCalls);
    }

    [Fact]
    public void SwitchModeWritesWithoutPreReading()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var cfg = RigConfig();
        var plan = new SwitchPlanner(new MonitorResolver(hw, cfg), cfg).PlanSource("Home");

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(SkipUnchanged: false));

        Assert.Equal(3, hw.WriteCalls);
        Assert.All(report.Results, r => Assert.Equal(SwitchOutcome.Applied, r.Outcome));
    }

    [Fact]
    public void ReportsAbsentMonitorsWithoutTouchingHardware()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").Absent = true;
        var (plan, _) = PlanWork(hw);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        var absent = report.Results.Single(r => r.Alias == "TopRight");
        Assert.Equal(SwitchOutcome.Absent, absent.Outcome);
        Assert.DoesNotContain(hw.WriteLog, w => w.GdiName == @"\\.\DISPLAY18");
        Assert.True(report.AnyWarned);
        Assert.False(report.AnyFailed);
    }

    [Fact]
    public void ReportsNotMappedMonitorsAlongsideAppliedWrites()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var topLeft = hw.PanelBySerial("1002");
        var plan = new SwitchPlan("Work",
            [new PlannedWrite("TopLeft", topLeft.Identity, topLeft.GdiName,
                VcpCode.InputSelect, 18, null)], ["Main"], [], []);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(Verify: false));

        Assert.Equal(SwitchOutcome.Applied,
            report.Results.Single(result => result.Alias == "TopLeft").Outcome);
        Assert.Equal(SwitchOutcome.NotMapped,
            report.Results.Single(result => result.Alias == "Main").Outcome);
        Assert.Equal(1, hw.WriteCalls);
    }

    [Fact]
    public void ReportsAbsentAndNotMappedWhenPlanHasNoWritesWithoutLoggingFailure()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var plan = new SwitchPlan("Work", [], ["Main"], ["TopRight"], []);
        var logPath = Path.Combine(Path.GetTempPath(), $"ddcmux-{Guid.NewGuid():N}.log");

        try
        {
            var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

            Assert.Equal(2, report.Results.Count);
            Assert.Equal(SwitchOutcome.Absent,
                report.Results.Single(result => result.Alias == "TopRight").Outcome);
            var notMapped = report.Results.Single(result => result.Alias == "Main");
            Assert.Equal(SwitchOutcome.NotMapped, notMapped.Outcome);
            Assert.Contains("Work", notMapped.Detail!);
            Assert.True(report.AnyWarned);
            Assert.False(report.AnyFailed);
            Assert.Equal(0, hw.WriteCalls);

            FailureLog.Record(report, logPath);
            Assert.False(File.Exists(logPath));
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [Fact]
    public void SkipsVerificationEntirelyWhenAskedTo()
    {
        var (plan, hw) = PlanWork();

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(Verify: false));

        Assert.Equal(3, hw.WriteCalls);
        Assert.Equal(0, hw.ReadCalls);
        Assert.All(report.Results, r =>
        {
            Assert.Equal(SwitchOutcome.Applied, r.Outcome);
            Assert.Contains("not verified", r.Detail!);
        });
    }

    [Fact]
    public void VerifiedInputPlanUsesTheLegacyWriteRefreshPollAndConfirmTrace()
    {
        var (plan, inner) = PlanWork();
        var hw = new TraceHardware(inner);

        new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        Assert.Equal(
        [
            "Write:DISPLAY17:60:18", "Write:DISPLAY18:60:18", "Write:DISPLAY19:60:17",
            "Enumerate",
            "Read:DISPLAY17:60", "Read:DISPLAY18:60", "Read:DISPLAY19:60",
            "Read:DISPLAY17:60", "Read:DISPLAY18:60", "Read:DISPLAY19:60"
        ],
        hw.Trace);
    }

    [Fact]
    public void VerificationResolvesTheOriginalSerialToItsFreshGdiNameAfterTheWrite()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hw = new TopologyChangingHardware(inner, panel, @"\\.\DISPLAY20");
        var plan = new SwitchPlan("Manual",
            [new PlannedWrite("TopLeft", panel.Identity, panel.GdiName, VcpCode.InputSelect, 18, null)],
            [], [], []);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        Assert.Equal(SwitchOutcome.Applied, Assert.Single(report.Results).Outcome);
        Assert.Equal(
        [
            "Write:DISPLAY17:60:18", "Enumerate",
            "Read:DISPLAY20:60", "Read:DISPLAY20:60"
        ],
        hw.Trace);
    }

    [Fact]
    public void NoVerifyInputPlanUsesOnlyOneWriteForEveryPlannedWrite()
    {
        var (plan, inner) = PlanWork();
        var hw = new TraceHardware(inner);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(Verify: false));

        Assert.All(report.Results, result => Assert.Equal(SwitchOutcome.Applied, result.Outcome));
        Assert.Equal(
        [
            "Write:DISPLAY17:60:18", "Write:DISPLAY18:60:18", "Write:DISPLAY19:60:17"
        ],
        hw.Trace);
    }

    [Fact]
    public void DoesNotParalleliseWrites()
    {
        var (plan, hw) = PlanWork();
        new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(Verify: false));

        Assert.Equal(3, hw.WriteLog.Count);
        Assert.Equal(3, hw.WriteLog.Select(w => w.GdiName).Distinct().Count());
    }

    [Fact]
    public void AppliesSeveralCodesOnOneMonitor()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var identity = hw.Enumerate()[0].Identity;
        var plan = new SwitchPlan("Manual",
            [
                new PlannedWrite("TopLeft", identity, @"\\.\DISPLAY17", VcpCode.Brightness, 55, null),
                new PlannedWrite("TopLeft", identity, @"\\.\DISPLAY17", 0x12, 40, null)
            ], [], [], []);

        var report = new SwitchExecutor(hw).ExecuteLegacyRaw(plan, new ExecuteOptions());

        Assert.Equal(2, report.Results.Count);
        Assert.All(report.Results, r => Assert.Equal(SwitchOutcome.Applied, r.Outcome));
    }

    [Fact]
    public void MultiCodePlanWritesAndVerifiesEachPlannedWriteInPlanOrder()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hw = new TraceHardware(inner);
        var plan = new SwitchPlan("Manual",
        [
            new PlannedWrite("TopLeft", panel.Identity, panel.GdiName, VcpCode.Brightness, 55, null),
            new PlannedWrite("TopLeft", panel.Identity, panel.GdiName, 0x12, 40, null)
        ], [], [], []);

        new SwitchExecutor(hw).ExecuteLegacyRaw(plan, new ExecuteOptions());

        Assert.Equal(
        [
            "Write:DISPLAY17:10:55", "Write:DISPLAY17:12:40", "Enumerate",
            "Read:DISPLAY17:10", "Read:DISPLAY17:12", "Read:DISPLAY17:10", "Read:DISPLAY17:12"
        ],
        hw.Trace);
    }

    [Fact]
    public void AbsentAndCollisionRowsDoNotAddHardwareOperationsBeyondThePlannedWrite()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hw = new TraceHardware(inner);
        var plan = new SwitchPlan("Manual",
            [new PlannedWrite("TopLeft", panel.Identity, panel.GdiName, VcpCode.InputSelect, 18, null)],
            [], ["Missing"],
            [new PlannedCollision("Duplicate", "TopLeft", VcpCode.InputSelect, 18, "same panel")]);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(Verify: false));

        Assert.Equal(SwitchOutcome.Absent, report.Results[0].Outcome);
        Assert.Equal(SwitchOutcome.Collision, report.Results[1].Outcome);
        Assert.Equal(["Write:DISPLAY17:60:18"], hw.Trace);
    }

    [Fact]
    public void UsesEachCodesOwnPollBudget()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").CodesThatNeverTake.Add(VcpCode.Brightness);
        var identity = hw.PanelBySerial("1002").Identity;
        var plan = new SwitchPlan("Manual",
            [
                new PlannedWrite("TopLeft", identity, @"\\.\DISPLAY17", VcpCode.InputSelect, 18, null),
                new PlannedWrite("TopLeft", identity, @"\\.\DISPLAY17", VcpCode.Brightness, 55, null)
            ], [], [], []);

        new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(RetryCount: 0));

        // Input gets one confirmation read; brightness uses max(2, 300 / 61) == 4, not the
        // input-select budget.
        Assert.Equal(6, hw.ReadCalls);
    }

    [Fact]
    public void ReportsMonitorThatDisappearsAfterWriteAsAbsentWithoutReadingStaleGdiName()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var disappearing = inner.PanelBySerial("1002");
        var hw = new DisappearAfterWriteHardware(inner, disappearing);
        var plan = new SwitchPlan("Manual",
            [new PlannedWrite("TopLeft", disappearing.Identity, disappearing.GdiName,
                VcpCode.InputSelect, 18, null)], [], [], []);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        var result = Assert.Single(report.Results);
        Assert.Equal(SwitchOutcome.Absent, result.Outcome);
        Assert.Equal(0, inner.ReadCalls);
        Assert.True(report.AnyWarned);
        Assert.False(report.AnyFailed);
    }

    [Fact]
    public void ReturnsEmptyReportForAPlanWithNoWritesOrSkippedMonitors()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var plan = new SwitchPlan("Work", [], [], [], []);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions());

        Assert.Empty(report.Results);
        Assert.Equal(0, hw.WriteCalls);
    }

    private sealed class DisappearAfterWriteHardware(FakeHardware inner, FakeHardware.Panel panel)
        : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();
        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);
        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);
        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var written = inner.Write(monitor, code, value);
            panel.Absent = true;
            return written;
        }
    }

    private sealed class TraceHardware(IMonitorHardware inner) : IMonitorHardware
    {
        public List<string> Trace { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            Trace.Add("Enumerate");
            return inner.Enumerate();
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            Trace.Add($"Read:{MonitorName(monitor)}:{code:X2}");
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            Trace.Add($"ReadMany:{MonitorName(monitor)}:{string.Join(',', codes.Select(code => code.ToString("X2")))}");
            var readings = inner.ReadMany(monitor, codes);
            foreach (var reading in readings)
                Trace.Add($"Read:{MonitorName(monitor)}:{reading.Code:X2}");
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Trace.Add($"Write:{MonitorName(monitor)}:{code:X2}:{value}");
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor)
        {
            Trace.Add($"GetSupportedInputs:{MonitorName(monitor)}");
            return inner.GetSupportedInputs(monitor);
        }

        public string? GetCapabilitiesString(MonitorRef monitor)
        {
            Trace.Add($"GetCapabilitiesString:{MonitorName(monitor)}");
            return inner.GetCapabilitiesString(monitor);
        }

        private static string MonitorName(MonitorRef monitor) => monitor.GdiName.Split('\\').Last();
    }

    private sealed class TopologyChangingHardware(
        FakeHardware inner,
        FakeHardware.Panel panel,
        string refreshedGdiName) : IMonitorHardware
    {
        public List<string> Trace { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            Trace.Add("Enumerate");
            return inner.Enumerate()
                .OrderBy(monitor => monitor.Identity.EdidSerial == panel.Identity.EdidSerial ? 1 : 0)
                .ToList();
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            Trace.Add($"Read:{MonitorName(monitor)}:{code:X2}");
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = inner.ReadMany(monitor, codes);
            foreach (var reading in readings)
                Trace.Add($"Read:{MonitorName(monitor)}:{reading.Code:X2}");
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Trace.Add($"Write:{MonitorName(monitor)}:{code:X2}:{value}");
            var written = inner.Write(monitor, code, value);
            panel.GdiName = refreshedGdiName;
            return written;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) => inner.GetCapabilitiesString(monitor);

        private static string MonitorName(MonitorRef monitor) => monitor.GdiName.Split('\\').Last();
    }
}
