using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public class ReconcileTests
{
    private static DdcMuxConfig RigConfig(string? desired = null) => new()
    {
        Sources = { "Home", "Work" },
        DesiredSource = desired,
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new() { Value = 17, Label = "Home" }, new() { Value = 18, Label = "Work" } } },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
                Inputs = { new() { Value = 15, Label = "Home" }, new() { Value = 18, Label = "Work" } } }
        }
    };

    private static CommandContext ContextFor(IMonitorHardware hw, DdcMuxConfig cfg)
        => new(cfg, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), hw);

    [Fact]
    public void ReconcileUsesDesiredSourceWhenNoneIsGiven()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw, RigConfig(desired: "Work"));

        var report = ReconcileFlow.Reconcile(ctx, source: null, verify: true);

        Assert.False(report.AnyFailed);
        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void ReconcileSkipsMonitorsAlreadyCorrect()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw, RigConfig(desired: "Home"));

        var report = ReconcileFlow.Reconcile(ctx, source: null, verify: true);

        Assert.All(report.Results, r => Assert.Equal(SwitchOutcome.AlreadyCorrect, r.Outcome));
        Assert.Equal(0, hw.WriteCalls);
    }

    [Fact]
    public void ReconcileFixesOnlyTheDriftedMonitor()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").Values[VcpCode.InputSelect] = 18;
        var ctx = ContextFor(hw, RigConfig(desired: "Home"));

        var report = ReconcileFlow.Reconcile(ctx, source: null, verify: true);

        Assert.Equal(SwitchOutcome.AlreadyCorrect, report.Results.Single(r => r.Alias == "TopLeft").Outcome);
        Assert.Equal(SwitchOutcome.Applied, report.Results.Single(r => r.Alias == "TopRight").Outcome);
        Assert.Equal(1, hw.WriteCalls);
    }

    [Fact]
    public void ReconcileRepairsAMonitorThatWasAbsentDuringTheEarlierSwitch()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var cfg = RigConfig();
        var ctx = ContextFor(hw, cfg);

        hw.PanelBySerial("1001").Absent = true;
        var first = SwitchFlow.Apply(ctx, "Work", verify: true, skipUnchanged: false);
        Assert.Contains(first.Results, r => r.Alias == "TopRight" && r.Outcome == SwitchOutcome.Absent);

        hw.PanelBySerial("1001").Absent = false;
        var second = ReconcileFlow.Reconcile(ctx, source: null, verify: true);

        Assert.Equal(18u, hw.PanelBySerial("1001").Values[VcpCode.InputSelect]);
        Assert.False(second.AnyFailed);
    }

    [Fact]
    public void ReconcileWithoutADesiredSourceIsAConfigError()
    {
        var ctx = ContextFor(FakeHardware.ThreeMonitorRig(), RigConfig(desired: null));
        Assert.Throws<SwitchPlanException>(() => ReconcileFlow.Reconcile(ctx, source: null, verify: true));
    }

    [Fact]
    public void ReconcileAcceptsAnExplicitSourceOverride()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw, RigConfig(desired: "Home"));

        ReconcileFlow.Reconcile(ctx, source: "Work", verify: true);

        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
        Assert.Equal("Work", ctx.Config.DesiredSource);
    }

    [Fact]
    public void ReconcileWithNoHardwarePersistsTheExplicitCanonicalDesiredSource()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        foreach (var serial in new[] { "1002", "1001", "DEMO000001" })
            hw.PanelBySerial(serial).Absent = true;
        var ctx = ContextFor(hw, RigConfig());

        try
        {
            var exit = ReconcileCommand.Run(
                new ParsedArgs("reconcile", ["work"], false, false, false), ctx);

            Assert.Equal(ExitCode.NoHardware, exit);
            Assert.Equal("Work", ConfigStore.Load(ctx.ConfigPath).DesiredSource);
            Assert.Equal(0, hw.WriteCalls);
        }
        finally
        {
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void ReconcileDoesNotWriteWhenMonitorsAppearAfterItsAuthoritativeSnapshot()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hw = new AppearingAfterFirstEnumerationHardware(inner);
        var ctx = ContextFor(hw, RigConfig());

        try
        {
            var exit = ReconcileCommand.Run(
                new ParsedArgs("reconcile", ["work"], false, false, false), ctx);

            Assert.Equal(ExitCode.NoHardware, exit);
            Assert.Equal("Work", ConfigStore.Load(ctx.ConfigPath).DesiredSource);
            Assert.Equal(0, hw.WriteCalls);
            Assert.Equal(1, hw.EnumerateCalls);
        }
        finally
        {
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void QueuedReconcileLoadsDesiredSourceAfterTheCompletedSwitch()
    {
        var configPath = Path.Combine(
            Path.GetTempPath(),
            "ddcmux-queued-reconcile-" + Guid.NewGuid().ToString("N") + ".json");
        var hardware = FakeHardware.ThreeMonitorRig();
        ConfigStore.Save(RigConfig(desired: "Home"), configPath);

        using var contextCreated = new ManualResetEventSlim();
        HardwareLock? heldLock = null;
        Thread? worker = null;
        Exception? workerException = null;
        var exit = -1;

        try
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out heldLock));

            worker = new Thread(() =>
            {
                try
                {
                    exit = Program.Run(
                        ["reconcile"],
                        () =>
                        {
                            var context = new CommandContext(
                                ConfigStore.Load(configPath),
                                configPath,
                                hardware);
                            contextCreated.Set();
                            return context;
                        });
                }
                catch (Exception exception)
                {
                    workerException = exception;
                }
            });
            worker.Start();

            var queuedOnHardwareMutex = SpinWait.SpinUntil(
                () => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0,
                TimeSpan.FromSeconds(2));
            var contextWasCreatedWhileQueued = contextCreated.IsSet;

            var switchContext = new CommandContext(
                ConfigStore.Load(configPath),
                configPath,
                hardware);
            SwitchFlow.Apply(
                switchContext,
                "Work",
                verify: false,
                skipUnchanged: false);
            switchContext.SaveConfig();
            var writesAfterCompletedSwitch = hardware.WriteCalls;

            heldLock!.Dispose();
            heldLock = null;
            var joined = worker.Join(TimeSpan.FromSeconds(10));

            Assert.True(queuedOnHardwareMutex, "the worker must reach the hardware mutex wait");
            Assert.False(
                contextWasCreatedWhileQueued,
                "a queued command must not load profile state before it owns the hardware mutex");
            Assert.True(joined);
            Assert.Null(workerException);
            Assert.Equal((int)ExitCode.Ok, exit);
            Assert.Equal("Work", ConfigStore.Load(configPath).DesiredSource);
            Assert.Equal(18u, hardware.PanelBySerial("1002").Values[VcpCode.InputSelect]);
            Assert.Equal(18u, hardware.PanelBySerial("1001").Values[VcpCode.InputSelect]);
            Assert.Equal(writesAfterCompletedSwitch, hardware.WriteCalls);
        }
        finally
        {
            heldLock?.Dispose();
            if (worker?.IsAlive == true)
                worker.Join(TimeSpan.FromSeconds(10));
            File.Delete(configPath);
        }
    }

    private sealed class AppearingAfterFirstEnumerationHardware(FakeHardware inner) : IMonitorHardware
    {
        public int EnumerateCalls { get; private set; }
        public int WriteCalls => inner.WriteCalls;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
            ++EnumerateCalls == 1 ? [] : inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value) => inner.Write(monitor, code, value);

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
