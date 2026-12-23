using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class SwitchExecutorFailureTests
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

    private static SwitchPlan PlanWork(FakeHardware hw)
    {
        var cfg = RigConfig();
        return new SwitchPlanner(new MonitorResolver(hw, cfg), cfg).PlanSource("Work");
    }

    private static MonitorResult ResultFor(SwitchReport report, string alias)
        => report.Results.Single(r => r.Alias == alias);

    [Fact]
    public void RetriesAMissedWriteAndReportsRecovered()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").WritesToDrop = 1;

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.Recovered, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
        Assert.False(report.AnyFailed);
        Assert.Equal(2, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY17"));
    }

    [Fact]
    public void RetryUsesTheLegacyRefreshAndPollTraceForOnlyTheUnresolvedWrite()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        inner.PanelBySerial("1002").WritesToDrop = 1;
        var hw = new TraceHardware(inner);

        new SwitchExecutor(hw).Execute(PlanWork(inner), new ExecuteOptions(RetryCount: 1));

        var expected = new List<string>
        {
            "Write:DISPLAY17:60:18", "Write:DISPLAY18:60:18", "Write:DISPLAY19:60:17",
            "Enumerate",
            "Read:DISPLAY17:60", "Read:DISPLAY18:60", "Read:DISPLAY19:60"
        };
        expected.AddRange(Enumerable.Repeat("Read:DISPLAY17:60", 31));
        expected.AddRange(
        [
            "Read:DISPLAY18:60", "Read:DISPLAY19:60",
            "Write:DISPLAY17:60:18", "Enumerate",
            "Read:DISPLAY17:60", "Read:DISPLAY17:60"
        ]);

        Assert.Equal(expected, hw.Trace);
    }

    [Fact]
    public void ReportsFailedWhenTheValueNeverTakes()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").CodesThatNeverTake.Add(VcpCode.InputSelect);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.Failed, ResultFor(report, "TopRight").Outcome);
        Assert.True(report.AnyFailed);
        Assert.Equal(SwitchOutcome.Applied, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(SwitchOutcome.Applied, ResultFor(report, "Main").Outcome);
    }

    [Fact]
    public void ExhaustsExactlyRetryCountAttempts()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").CodesThatNeverTake.Add(VcpCode.InputSelect);

        new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 2));

        Assert.Equal(3, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY18"));
    }

    [Fact]
    public void ClassifiesAnAutoReturnAsNoSourceOnTarget()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 1));

        var result = ResultFor(report, "TopLeft");
        Assert.Equal(SwitchOutcome.NoSourceOnTarget, result.Outcome);
        Assert.Contains("no live source", result.Detail!);
        Assert.Equal(17u, result.LastRead);
    }

    [Fact]
    public void AutoReturnUsesTheLegacyTargetThenReversionTraceWithoutRetrying()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        inner.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);
        var hw = new TraceHardware(inner);

        new SwitchExecutor(hw).Execute(PlanWork(inner), new ExecuteOptions(RetryCount: 3));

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
    public void DoesNotRetryAnAutoReturn()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);

        new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 3));

        Assert.Equal(1, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY17"));
    }

    [Fact]
    public void AnAutoReturnIsWarnedNotFailed()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions());

        Assert.False(report.AnyFailed);
        Assert.True(report.AnyWarned);
    }

    [Fact]
    public void FailedReadsDoNotCountAsMismatches()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").ReadsToFail = 10;

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions());

        Assert.Equal(SwitchOutcome.Applied, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(1, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY17"));
    }

    [Fact]
    public void ATransientValueNobodyWroteDoesNotCauseAFailure()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.TransientReads.Enqueue(15);
        panel.TransientReads.Enqueue(15);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions());

        Assert.Equal(SwitchOutcome.Applied, ResultFor(report, "TopLeft").Outcome);
    }

    [Fact]
    public void GivesUpWhenAPanelDisappearsMidSwitch()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var plan = PlanWork(hw);
        hw.PanelBySerial("1001").Absent = true;

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.Absent, ResultFor(report, "TopRight").Outcome);
        Assert.False(report.AnyFailed);
    }

    [Fact]
    public void MixedOutcomesAreAllReportedIndependently()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").WritesToDrop = 1;
        hw.PanelBySerial("1001").CodesThatNeverTake.Add(VcpCode.InputSelect);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.Recovered, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(SwitchOutcome.Failed, ResultFor(report, "TopRight").Outcome);
        Assert.Equal(SwitchOutcome.Applied, ResultFor(report, "Main").Outcome);
        Assert.True(report.AnyFailed);
    }

    [Fact]
    public void ZeroRetryCountMeansOneAttemptOnly()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").WritesToDrop = 1;

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 0));

        Assert.Equal(SwitchOutcome.Failed, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(1, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY17"));
    }

    [Fact]
    public void InputSelectFailureUsesTheThirtyTwoPollSettleBudgetAndOneFailureLogRow()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        inner.PanelBySerial("1002").CodesThatNeverTake.Add(VcpCode.InputSelect);
        var hw = new TraceHardware(inner);
        var logPath = Path.Combine(Path.GetTempPath(), $"ddcmux-{Guid.NewGuid():N}.log");

        try
        {
            var report = new SwitchExecutor(hw).Execute(PlanWork(inner), new ExecuteOptions(RetryCount: 0));

            Assert.Equal(32, hw.Trace.Count(operation => operation == "Read:DISPLAY17:60"));
            FailureLog.Record(report, logPath);
            var row = Assert.Single(File.ReadAllLines(logPath));
            Assert.Matches(
                @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} FAILED TopLeft VCP 60 expected 18 got 17 - Wrote 18 but the monitor still reports 17\.$",
                row);
        }
        finally
        {
            File.Delete(logPath);
        }
    }

    [Fact]
    public void ClassifiesAutoReturnEvenWhenAnotherPanelFails()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").AutoReturn =
            (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);
        hw.PanelBySerial("1001").CodesThatNeverTake.Add(VcpCode.InputSelect);

        var report = new SwitchExecutor(hw).Execute(PlanWork(hw), new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.NoSourceOnTarget, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(SwitchOutcome.Failed, ResultFor(report, "TopRight").Outcome);
        Assert.Equal(1, hw.WriteLog.Count(w => w.GdiName == @"\\.\DISPLAY17"));
    }

    [Fact]
    public void RetriesAMissedNonInputWrite()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.WritesToDrop = 1;
        var plan = new SwitchPlan("Manual",
            [new PlannedWrite("TopLeft", panel.Identity, panel.GdiName, VcpCode.Brightness, 55, null)],
            [], [], []);

        var report = new SwitchExecutor(hw).Execute(plan, new ExecuteOptions(RetryCount: 1));

        Assert.Equal(SwitchOutcome.Recovered, ResultFor(report, "TopLeft").Outcome);
        Assert.Equal(2, hw.WriteLog.Count(w => w.Code == VcpCode.Brightness));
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

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) => inner.GetCapabilitiesString(monitor);

        private static string MonitorName(MonitorRef monitor) => monitor.GdiName.Split('\\').Last();
    }
}
