using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class VcpExecutorTests
{
    private static readonly MonitorIdentity Identity = new("serial-1", "Test Panel", 1);

    [Fact]
    public void FreshlyEnumeratesAndResolvesTheSerialBeforeWriting()
    {
        var panel = new FakeHardware.Panel
        {
            Identity = Identity,
            GdiName = @"\\.\DISPLAY-LIVE"
        };
        panel.Values[VcpCode.Brightness] = 20;
        var hardware = new FakeHardware().Add(panel);
        var plan = Plan(Write(gdiName: @"\\.\DISPLAY-STALE"));

        var report = new VcpExecutor(hardware).Execute(
            plan,
            new VcpExecutionOptions(Verify: false));

        Assert.Equal(1, hardware.EnumerateCalls);
        Assert.Equal(
            [(@"\\.\DISPLAY-LIVE", VcpCode.Brightness, 50u)],
            hardware.WriteLog);
        Assert.Equal(VcpOperationOutcome.Applied, Assert.Single(report.Results).Outcome);
    }

    [Fact]
    public void ReportsPreflightThenPlanOrderWhileTheFirstSerialCodeClaimWins()
    {
        var panel = Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 20));
        var hardware = new FakeHardware().Add(panel);
        var absentIdentity = new MonitorIdentity("absent", "Missing Panel", 2);
        var preflight = new VcpOperationResult(
            "excluded", "serial-x", "input-select", VcpCode.InputSelect,
            17, 18, 100, VcpOperationOutcome.Excluded, "excluded by request");
        var plan = new VcpWritePlan("test", [
            Write(alias: "first", target: 40),
            Write(alias: "collision", target: 60),
            Write(alias: "absent", identity: absentIdentity, target: 70)
        ], [preflight]);

        var report = new VcpExecutor(hardware).Execute(
            plan,
            new VcpExecutionOptions(Verify: false));

        Assert.Equal(
            [
                VcpOperationOutcome.Excluded,
                VcpOperationOutcome.Applied,
                VcpOperationOutcome.Collision,
                VcpOperationOutcome.Absent
            ],
            report.Results.Select(result => result.Outcome));
        Assert.Equal(["excluded", "first", "collision", "absent"],
            report.Results.Select(result => result.Alias));
        Assert.Equal([(@"\\.\DISPLAY-LIVE", VcpCode.Brightness, 40u)], hardware.WriteLog);
        Assert.True(report.AnyFailed);
    }

    [Fact]
    public void SkipUnchangedUsesALiveReadAndDoesNotWrite()
    {
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 50)));

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(current: 20, target: 50)),
            new VcpExecutionOptions(SkipUnchanged: true));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.AlreadyCorrect, result.Outcome);
        Assert.Equal(50u, result.Before);
        Assert.Equal(100u, result.Maximum);
        Assert.Equal(1, hardware.ReadCalls);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void AcknowledgementOnlyPowerOffReportsUnverifiableWithoutReadingBack()
    {
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (0xD6, 1)));

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(
                setting: "power",
                code: 0xD6,
                target: 4,
                current: 1,
                verification: VerificationPolicy.AcknowledgementOnly)),
            new VcpExecutionOptions(SkipUnchanged: true));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.AcknowledgedUnverifiable, result.Outcome);
        Assert.Contains("acknowledged", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.False(report.AnyFailed);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(1, hardware.WriteCalls);
    }

    [Fact]
    public void RejectedAcknowledgementOnlyWriteFailsWithoutReadingOrRetrying()
    {
        var inner = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (0xD6, 1)));
        var hardware = new TracingHardware(inner, rejectWrites: true);

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(
                setting: "power",
                code: 0xD6,
                target: 4,
                current: 1,
                verification: VerificationPolicy.AcknowledgementOnly)),
            new VcpExecutionOptions(RetryCount: 3));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("rejected", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.True(report.AnyFailed);
        Assert.Equal(1, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void RejectedAcknowledgementOnlyWriteDoesNotPreventLaterTargetsFromWriting()
    {
        var secondIdentity = new MonitorIdentity("serial-2", "Second Panel", 2);
        var inner = new FakeHardware()
            .Add(Panel(Identity, @"\\.\DISPLAY-ONE", (0xD6, 1)))
            .Add(Panel(secondIdentity, @"\\.\DISPLAY-TWO", (0xD6, 1)));
        var hardware = new FirstWriteRejectingHardware(inner);

        var report = new VcpExecutor(hardware).Execute(
            Plan(
                Write(
                    alias: "first",
                    gdiName: @"\\.\DISPLAY-ONE",
                    setting: "power",
                    code: 0xD6,
                    target: 4,
                    current: 1,
                    verification: VerificationPolicy.AcknowledgementOnly),
                Write(
                    alias: "second",
                    identity: secondIdentity,
                    gdiName: @"\\.\DISPLAY-TWO",
                    setting: "power",
                    code: 0xD6,
                    target: 4,
                    current: 1,
                    verification: VerificationPolicy.AcknowledgementOnly)),
            new VcpExecutionOptions(RetryCount: 3));

        Assert.Equal(
            [VcpOperationOutcome.Failed, VcpOperationOutcome.AcknowledgedUnverifiable],
            report.Results.Select(result => result.Outcome));
        Assert.True(report.AnyFailed);
        Assert.Equal(2, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(1, inner.WriteCalls);
        Assert.Equal([(@"\\.\DISPLAY-TWO", 0xD6, 4u)], inner.WriteLog);
    }

    [Fact]
    public void RejectedManagedNoVerifyWriteIsStillFailed()
    {
        var inner = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 20)));
        var hardware = new TracingHardware(inner, rejectWrites: true);

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(target: 50)),
            new VcpExecutionOptions(Verify: false, RetryCount: 3));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("rejected", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void ManagedVerificationFailsClosedWithoutAnApprovedSettlePolicy()
    {
        const byte uncharacterizedCode = 0x12;
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (uncharacterizedCode, 20)));

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(setting: "contrast", code: uncharacterizedCode, target: 50)),
            new VcpExecutionOptions());

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("no approved settle policy", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void GenericExecutionIgnoresInjectedCompatibilitySettleMetadata()
    {
        const byte uncharacterizedCode = 0x12;
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (uncharacterizedCode, 20)));
        var write = Write(setting: null, code: uncharacterizedCode, target: 50) with
        {
            StaticSettle = SettleProfile.For(uncharacterizedCode)
        };

        var report = new VcpExecutor(hardware).Execute(
            Plan(write),
            new VcpExecutionOptions());

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("no approved settle policy", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void ManagedWriteIsPolledAndConfirmedAfterRefreshingTheMonitor()
    {
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 20)));

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(target: 50)),
            new VcpExecutionOptions());

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Applied, result.Outcome);
        Assert.Equal(20u, result.Before);
        Assert.Equal(50u, result.Target);
        Assert.Equal(2, hardware.EnumerateCalls);
        Assert.Equal(2, hardware.ReadCalls);
        Assert.Equal(1, hardware.WriteCalls);
    }

    [Fact]
    public void VerificationRebindsToTheRefreshedGdiNameBySerial()
    {
        var inner = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-WRITE", (VcpCode.Brightness, 20)));
        var hardware = new TracingHardware(inner, gdiAfterWrite: @"\\.\DISPLAY-VERIFY");

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(gdiName: @"\\.\DISPLAY-STALE", target: 50)),
            new VcpExecutionOptions());

        Assert.Equal(VcpOperationOutcome.Applied, Assert.Single(report.Results).Outcome);
        Assert.Contains(@"Write:\\.\DISPLAY-WRITE:10:50", hardware.Trace);
        Assert.Equal(2, hardware.Trace.Count(entry =>
            entry == @"Read:\\.\DISPLAY-VERIFY:10"));
    }

    [Theory]
    [InlineData(VcpCode.Brightness, 300, 4)]
    [InlineData(VcpCode.InputSelect, 2000, 32)]
    public void ManagedVerificationUsesTheApprovedPerCodeSettleBudget(
        byte code,
        int expectedBudgetMs,
        int expectedPolls)
    {
        var panel = Panel(Identity, @"\\.\DISPLAY-LIVE", (code, 20));
        panel.CodesThatNeverTake.Add(code);
        var hardware = new FakeHardware().Add(panel);

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(
                setting: code == VcpCode.Brightness ? "brightness" : "input-select",
                code: code,
                target: 50)),
            new VcpExecutionOptions(RetryCount: 0));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains($"{expectedBudgetMs}ms", result.Detail!);
        Assert.Contains($"{expectedPolls} polls", result.Detail!);
        Assert.Equal(expectedPolls, hardware.ReadCalls);
        Assert.Equal(1, hardware.WriteCalls);
    }

    [Fact]
    public void RetriesOnlyAfterTheFirstBudgetIsExhaustedAndReportsRecovery()
    {
        var panel = Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 20));
        panel.WritesToDrop = 1;
        var inner = new FakeHardware().Add(panel);
        var hardware = new TracingHardware(inner);

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(target: 50)),
            new VcpExecutionOptions(RetryCount: 1));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Recovered, result.Outcome);
        Assert.Contains("retry", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, hardware.WriteCalls);
        var firstWrite = hardware.Trace.FindIndex(entry => entry.StartsWith("Write:"));
        var secondWrite = hardware.Trace.FindIndex(firstWrite + 1, entry => entry.StartsWith("Write:"));
        Assert.Equal(4, hardware.Trace
            .Skip(firstWrite + 1)
            .Take(secondWrite - firstWrite - 1)
            .Count(entry => entry.StartsWith("Read:")));
    }

    [Fact]
    public void ObservedThenRevertedIsFailedAndNeverRetried()
    {
        var panel = Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.Brightness, 20));
        panel.AutoReturn = (VcpCode.Brightness, Target: 50, RevertTo: 20, ReadsBeforeRevert: 1);
        var hardware = new FakeHardware().Add(panel);

        var report = new VcpExecutor(hardware).Execute(
            Plan(Write(target: 50)),
            new VcpExecutionOptions(RetryCount: 3));

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("reported target 50", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reverted to 20", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not retried", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, hardware.WriteCalls);
        Assert.Equal(2, hardware.ReadCalls);
    }

    [Fact]
    public void WritesRemainInPlanOrderAndCompleteBeforeVerificationReads()
    {
        var secondIdentity = new MonitorIdentity("serial-2", "Second Panel", 2);
        var inner = new FakeHardware()
            .Add(Panel(Identity, @"\\.\DISPLAY1", (VcpCode.Brightness, 20)))
            .Add(Panel(secondIdentity, @"\\.\DISPLAY2", (VcpCode.InputSelect, 17)));
        var hardware = new TracingHardware(inner);

        new VcpExecutor(hardware).Execute(
            Plan(
                Write(alias: "first", target: 50),
                Write(
                    alias: "second",
                    identity: secondIdentity,
                    setting: "input-select",
                    code: VcpCode.InputSelect,
                    target: 18,
                    current: 17)),
            new VcpExecutionOptions());

        var operations = hardware.Trace
            .Where(entry => entry.StartsWith("Write:") || entry.StartsWith("Read:"))
            .ToList();
        Assert.StartsWith(@"Write:\\.\DISPLAY1:10:50", operations[0]);
        Assert.StartsWith(@"Write:\\.\DISPLAY2:60:18", operations[1]);
        Assert.StartsWith("Read:", operations[2]);
    }

    [Fact]
    public void SwitchFacadeCompatibilityUsesThePlannedHandleBeforeWritingAndReturnsLegacyDiagnostics()
    {
        var inner = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.InputSelect, 17)));
        var hardware = new TracingHardware(inner);
        var write = Write(
            gdiName: @"\\.\DISPLAY-LIVE",
            setting: "input-select",
            code: VcpCode.InputSelect,
            target: 18,
            current: null) with
        {
            StaticSettle = SettleProfile.For(VcpCode.InputSelect)
        };

        var report = new VcpExecutor(hardware).Execute(
            Plan(write),
            new VcpExecutionOptions(),
            VcpExecutionCompatibility.SwitchFacade);

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Applied, result.Outcome);
        Assert.Equal(18u, result.Diagnostics.LastObserved);
        Assert.Equal(VcpExecutionSignal.None, result.Diagnostics.Signal);
        Assert.Equal(
        [
            @"Write:\\.\DISPLAY-LIVE:60:18",
            "Enumerate",
            @"Read:\\.\DISPLAY-LIVE:60",
            @"Read:\\.\DISPLAY-LIVE:60"
        ],
        hardware.Trace);
    }

    [Fact]
    public void SwitchFacadeCompatibilityExposesObservedThenRevertedWithoutChangingGenericOutcome()
    {
        var panel = Panel(Identity, @"\\.\DISPLAY-LIVE", (VcpCode.InputSelect, 17));
        panel.AutoReturn = (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);
        var write = Write(
            gdiName: panel.GdiName,
            setting: "input-select",
            code: VcpCode.InputSelect,
            target: 18,
            current: null) with
        {
            StaticSettle = SettleProfile.For(VcpCode.InputSelect)
        };

        var report = new VcpExecutor(new FakeHardware().Add(panel)).Execute(
            Plan(write),
            new VcpExecutionOptions(RetryCount: 3),
            VcpExecutionCompatibility.SwitchFacade);

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Equal(VcpExecutionSignal.ObservedThenReverted, result.Diagnostics.Signal);
        Assert.Equal(17u, result.Diagnostics.LastObserved);
    }

    [Fact]
    public void SwitchFacadeCannotUseStaticSettleMetadataForNonInputCodes()
    {
        const byte uncharacterizedCode = 0x12;
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (uncharacterizedCode, 20)));
        var write = Write(setting: null, code: uncharacterizedCode, target: 50) with
        {
            StaticSettle = SettleProfile.For(uncharacterizedCode)
        };

        var report = new VcpExecutor(hardware).Execute(
            Plan(write),
            new VcpExecutionOptions(),
            VcpExecutionCompatibility.SwitchFacade);

        var result = Assert.Single(report.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("no approved settle policy", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void LegacyRawCompatibilityCanUseStaticSettleMetadataForArbitraryCodes()
    {
        const byte uncharacterizedCode = 0x12;
        var hardware = new FakeHardware().Add(
            Panel(Identity, @"\\.\DISPLAY-LIVE", (uncharacterizedCode, 20)));
        var write = Write(setting: null, code: uncharacterizedCode, target: 50) with
        {
            StaticSettle = SettleProfile.For(uncharacterizedCode)
        };

        var report = new VcpExecutor(hardware).Execute(
            Plan(write),
            new VcpExecutionOptions(),
            VcpExecutionCompatibility.LegacyRaw);

        Assert.Equal(VcpOperationOutcome.Recovered, Assert.Single(report.Results).Outcome);
        Assert.Equal(2, hardware.WriteCalls);
        Assert.True(hardware.ReadCalls > 0);
    }

    [Fact]
    public void LegacyRawCompatibilityGroupsWritesButPollsInOriginalPlanOrder()
    {
        var secondIdentity = new MonitorIdentity("serial-2", "Second Panel", 2);
        var inner = new FakeHardware()
            .Add(Panel(
                Identity,
                @"\\.\DISPLAY1",
                (VcpCode.Brightness, 20),
                (0x12, 30)))
            .Add(Panel(secondIdentity, @"\\.\DISPLAY2", (VcpCode.InputSelect, 17)));
        var hardware = new TracingHardware(inner);
        var first = Write(target: 50) with
        {
            StaticSettle = SettleProfile.For(VcpCode.Brightness)
        };
        var second = Write(
            alias: "second",
            identity: secondIdentity,
            gdiName: @"\\.\DISPLAY2",
            setting: "input-select",
            code: VcpCode.InputSelect,
            target: 18,
            current: 17) with
        {
            StaticSettle = SettleProfile.For(VcpCode.InputSelect)
        };
        var third = Write(
            gdiName: @"\\.\DISPLAY1",
            setting: null,
            code: 0x12,
            target: 40,
            current: 30) with
        {
            StaticSettle = SettleProfile.For(0x12)
        };

        new VcpExecutor(hardware).Execute(
            Plan(first, second, third),
            new VcpExecutionOptions(),
            VcpExecutionCompatibility.LegacyRaw);

        Assert.Equal(
        [
            @"Write:\\.\DISPLAY1:10:50",
            @"Write:\\.\DISPLAY1:12:40",
            @"Write:\\.\DISPLAY2:60:18",
            "Enumerate",
            @"Read:\\.\DISPLAY1:10",
            @"Read:\\.\DISPLAY2:60",
            @"Read:\\.\DISPLAY1:12",
            @"Read:\\.\DISPLAY1:10",
            @"Read:\\.\DISPLAY2:60",
            @"Read:\\.\DISPLAY1:12"
        ],
        hardware.Trace);
    }

    private static PlannedVcpWrite Write(
        string alias = "desk",
        MonitorIdentity? identity = null,
        string gdiName = @"\\.\DISPLAY1",
        string? setting = "brightness",
        byte code = VcpCode.Brightness,
        uint target = 50,
        uint? current = 20,
        VerificationPolicy verification = VerificationPolicy.Managed)
        => new(alias, identity ?? Identity, gdiName, setting, code, target, current, verification);

    private static VcpWritePlan Plan(
        params PlannedVcpWrite[] writes)
        => new("test", writes, []);

    private static FakeHardware.Panel Panel(
        MonitorIdentity identity,
        string gdiName,
        params (byte Code, uint Value)[] values)
    {
        var panel = new FakeHardware.Panel { Identity = identity, GdiName = gdiName };
        foreach (var (code, value) in values) panel.Values[code] = value;
        return panel;
    }

    private sealed class TracingHardware(
        FakeHardware inner,
        bool rejectWrites = false,
        string? gdiAfterWrite = null)
        : IMonitorHardware
    {
        public List<string> Trace { get; } = [];
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            Trace.Add("Enumerate");
            if (WriteCalls > 0 && gdiAfterWrite is not null)
                inner.PanelBySerial(Identity.EdidSerial).GdiName = gdiAfterWrite;
            return inner.Enumerate();
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadCalls++;
            Trace.Add($"Read:{monitor.GdiName}:{code:X2}");
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(
            MonitorRef monitor,
            IReadOnlyList<byte> codes)
            => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            WriteCalls++;
            Trace.Add($"Write:{monitor.GdiName}:{code:X2}:{value}");
            return !rejectWrites && inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor)
            => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor)
            => inner.GetCapabilitiesString(monitor);
    }

    private sealed class FirstWriteRejectingHardware(FakeHardware inner) : IMonitorHardware
    {
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadCalls++;
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
            => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            WriteCalls++;
            return WriteCalls != 1 && inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor)
            => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor)
            => inner.GetCapabilitiesString(monitor);
    }

    [Fact]
    public void PanelsSharingASerialAreToldApartByPortOrNotWrittenAtAll()
    {
        FakeHardware.Panel Twin(uint uid, string gdiName)
        {
            var panel = new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("0", "Twin", uid),
                GdiName = gdiName
            };
            panel.Values[VcpCode.Brightness] = 50;
            return panel;
        }

        static VcpWritePlan PlanFor(uint uid) => new(
            "test",
            [
                new PlannedVcpWrite(
                    "Twin", new MonitorIdentity("0", "Twin", uid), "", "brightness",
                    VcpCode.Brightness, 70, null, VerificationPolicy.Managed)
            ],
            []);

        var hardware = new FakeHardware()
            .Add(Twin(1, @"\\.\DISPLAY1"))
            .Add(Twin(2, @"\\.\DISPLAY2"));

        var known = new VcpExecutor(hardware).Execute(PlanFor(2), new VcpExecutionOptions());
        Assert.Equal(VcpOperationOutcome.Applied, Assert.Single(known.Results).Outcome);
        Assert.Equal([@"\\.\DISPLAY2"], hardware.WriteLog.Select(write => write.GdiName));

        var unknown = new VcpExecutor(hardware).Execute(PlanFor(3), new VcpExecutionOptions());
        var result = Assert.Single(unknown.Results);
        Assert.Equal(VcpOperationOutcome.Failed, result.Outcome);
        Assert.Contains("No write was attempted", result.Detail);
        Assert.Single(hardware.WriteLog);
    }

    [Theory]
    [InlineData(2u, VcpOperationOutcome.Applied, @"\\.\DISPLAY2")]
    [InlineData(3u, VcpOperationOutcome.Failed, null)]
    [InlineData(4u, VcpOperationOutcome.Absent, null)]
    public void PanelsWithoutASerialAreFoundOnlyByAnUnambiguousPort(
        uint uid,
        VcpOperationOutcome expected,
        string? writtenTo)
    {
        var hardware = new FakeHardware();
        foreach (var (panelUid, gdiName) in new[]
                 {
                     (1u, @"\\.\DISPLAY1"), (2u, @"\\.\DISPLAY2"),
                     (3u, @"\\.\DISPLAY3"), (3u, @"\\.\DISPLAY4")
                 })
        {
            var panel = new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("", "Generic", panelUid),
                GdiName = gdiName
            };
            panel.Values[VcpCode.Brightness] = 50;
            hardware.Add(panel);
        }

        var report = new VcpExecutor(hardware).Execute(
            new VcpWritePlan(
                "test",
                [
                    new PlannedVcpWrite(
                        "Generic", new MonitorIdentity("", "Generic", uid), "", "brightness",
                        VcpCode.Brightness, 70, null, VerificationPolicy.Managed)
                ],
                []),
            new VcpExecutionOptions());

        Assert.Equal(expected, Assert.Single(report.Results).Outcome);
        Assert.Equal(
            writtenTo is null ? [] : [writtenTo],
            hardware.WriteLog.Select(write => write.GdiName));
    }
}
