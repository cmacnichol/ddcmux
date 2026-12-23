using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class SettingsAdjustmentPlannerTests
{
    [Fact]
    public void AdjustmentClampsNegativeSignedDeltaAtZeroWithoutUnsignedWraparound()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 5, maximum: 100);
        var monitor = Selected("Desk", "SERIAL-A", "DISPLAY-A");

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [monitor],
            VcpSettingCatalog.Require("brightness"),
            delta: -10);

        var write = Assert.Single(plan.Writes);
        Assert.Equal("Desk", write.Alias);
        Assert.Equal("brightness", write.Setting);
        Assert.Equal(VcpCode.Brightness, write.Code);
        Assert.Equal(5u, write.CurrentValue);
        Assert.Equal(0u, write.Target);
        Assert.Equal(VerificationPolicy.Managed, write.Verification);
        Assert.Empty(plan.PreflightResults);
        Assert.Equal(1, hardware.ReadCalls);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void AdjustmentUsesEachMonitorsMaximumAndClampsCheckedPositiveOverflow()
    {
        var hardware = new TestHardware()
            .AddReading("DISPLAY-A", current: 90, maximum: 100)
            .AddReading("DISPLAY-B", current: 40, maximum: 55);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A"),
             Selected("Studio", "SERIAL-B", "DISPLAY-B")],
            VcpSettingCatalog.Require("brightness"),
            long.MaxValue);

        Assert.Equal(100u, Assert.Single(plan.Writes, write => write.Alias == "Desk").Target);
        Assert.Equal(55u, Assert.Single(plan.Writes, write => write.Alias == "Studio").Target);
        Assert.Equal(2, hardware.ReadCalls);
        Assert.Empty(plan.PreflightResults);
    }

    [Fact]
    public void AdjustmentReportsUnreadableReadWithoutPlanningAWrite()
    {
        var hardware = new TestHardware()
            .AddReading("DISPLAY-A", new VcpReading(VcpCode.Brightness, Ok: false, 0, 0));
        var monitor = Selected("Desk", "SERIAL-A", "DISPLAY-A");

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [monitor],
            VcpSettingCatalog.Require("brightness"),
            delta: 5);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal("Desk", result.Alias);
        Assert.Equal(VcpOperationOutcome.Unreadable, result.Outcome);
        Assert.Null(result.Before);
        Assert.Null(result.Target);
        Assert.Null(result.Maximum);
    }

    [Fact]
    public void AdjustmentTreatsCurrentAboveMaximumAsUnreadableBounds()
    {
        var hardware = new TestHardware().AddReading("DISPLAY-A", current: 51, maximum: 50);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("brightness"),
            delta: -1);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal(VcpOperationOutcome.Unreadable, result.Outcome);
        Assert.Equal(51u, result.Before);
        Assert.Equal(50u, result.Maximum);
        Assert.Equal(1, hardware.ReadCalls);
    }

    [Fact]
    public void AdjustmentReportsAbsentTargetWithoutReadingHardware()
    {
        var hardware = new TestHardware();
        var absent = new SelectedMonitor(
            "Offline",
            new MonitorIdentity("SERIAL-OFF", "Saved Model", 9),
            GdiName: null,
            "Saved Model",
            Present: false);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [absent],
            VcpSettingCatalog.Require("brightness"),
            delta: 5);

        Assert.Empty(plan.Writes);
        Assert.Equal(VcpOperationOutcome.Absent, Assert.Single(plan.PreflightResults).Outcome);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void AdjustmentReportsMissingActiveReferenceAsUnsupportedWithoutReadingHardware()
    {
        var hardware = new TestHardware();
        var unresolved = new SelectedMonitor(
            "Desk",
            new MonitorIdentity("SERIAL-A", "Test Model", 1),
            GdiName: null,
            "Test Model",
            Present: true);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [unresolved],
            VcpSettingCatalog.Require("brightness"),
            delta: 5);

        Assert.Empty(plan.Writes);
        Assert.Equal(VcpOperationOutcome.Unsupported, Assert.Single(plan.PreflightResults).Outcome);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Theory]
    [InlineData(0, 50, 50)]
    [InlineData(-5, 0, 100)]
    [InlineData(5, 100, 100)]
    public void AdjustmentReportsClampedNoOpAsAlreadyCorrect(
        long delta,
        uint current,
        uint maximum)
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current, maximum);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("brightness"),
            delta);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal(VcpOperationOutcome.AlreadyCorrect, result.Outcome);
        Assert.Equal(current, result.Before);
        Assert.Equal(current, result.Target);
        Assert.Equal(maximum, result.Maximum);
    }

    [Fact]
    public void AdjustmentRejectsCatalogDisabledSettingBeforeAnyHardwareRead()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 50, maximum: 100);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("contrast"),
            delta: 5);

        Assert.Empty(plan.Writes);
        Assert.Equal(VcpOperationOutcome.Unsupported, Assert.Single(plan.PreflightResults).Outcome);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void AdjustmentRejectsForgedCatalogDefinitionBeforeAnyHardwareRead()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 50, maximum: 100);
        var forged = VcpSettingCatalog.Require("brightness") with { Code = 0x12 };

        var plan = new SettingsAdjustmentPlanner(hardware).PlanAdjustment(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            forged,
            delta: 5);

        Assert.Empty(plan.Writes);
        Assert.Equal(VcpOperationOutcome.Unsupported, Assert.Single(plan.PreflightResults).Outcome);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void CycleUsesCallerOrderRatherThanSortingValues()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 20, maximum: 100);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanCycle(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("brightness"),
            [10, 20, 5]);

        var write = Assert.Single(plan.Writes);
        Assert.Equal(5u, write.Target);
        Assert.Equal(20u, write.CurrentValue);
        Assert.Equal("brightness", write.Setting);
        Assert.Empty(plan.PreflightResults);
        Assert.Equal(1, hardware.ReadCalls);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void CycleWrapsFromLastCallerValueToFirst()
    {
        var plan = new SettingsAdjustmentPlanner(
            TestHardware.WithReading("DISPLAY-A", current: 5, maximum: 100)).PlanCycle(
                [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
                VcpSettingCatalog.Require("brightness"),
                [10, 20, 5]);

        Assert.Equal(10u, Assert.Single(plan.Writes).Target);
    }

    [Fact]
    public void CycleSelectsFirstCallerValueWhenCurrentIsNotListed()
    {
        var plan = new SettingsAdjustmentPlanner(
            TestHardware.WithReading("DISPLAY-A", current: 15, maximum: 100)).PlanCycle(
                [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
                VcpSettingCatalog.Require("brightness"),
                [70, 20, 5]);

        Assert.Equal(70u, Assert.Single(plan.Writes).Target);
    }

    [Fact]
    public void CycleRejectsDuplicateValuesBeforeReadingHardware()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 10, maximum: 100);

        var exception = Assert.Throws<ConfigException>(() =>
            new SettingsAdjustmentPlanner(hardware).PlanCycle(
                [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
                VcpSettingCatalog.Require("brightness"),
                [10, 20, 10]));

        Assert.Contains("unique", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void CycleRejectsFewerThanTwoValuesBeforeReadingHardware()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 10, maximum: 100);
        var planner = new SettingsAdjustmentPlanner(hardware);
        var monitor = Selected("Desk", "SERIAL-A", "DISPLAY-A");
        var setting = VcpSettingCatalog.Require("brightness");

        var empty = Assert.Throws<ConfigException>(
            () => planner.PlanCycle([monitor], setting, []));
        var single = Assert.Throws<ConfigException>(
            () => planner.PlanCycle([monitor], setting, [10]));

        Assert.Contains("at least two", empty.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("at least two", single.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void CycleReportsOutOfRangePerMonitorWhileOtherMonitorsProceed()
    {
        var hardware = new TestHardware()
            .AddReading("DISPLAY-A", current: 25, maximum: 100)
            .AddReading("DISPLAY-B", current: 25, maximum: 50);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanCycle(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A"),
             Selected("Studio", "SERIAL-B", "DISPLAY-B")],
            VcpSettingCatalog.Require("brightness"),
            [25, 75]);

        var write = Assert.Single(plan.Writes);
        Assert.Equal("Desk", write.Alias);
        Assert.Equal(75u, write.Target);

        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal("Studio", result.Alias);
        Assert.Equal(VcpOperationOutcome.OutOfRange, result.Outcome);
        Assert.Equal(25u, result.Before);
        Assert.Equal(75u, result.Target);
        Assert.Equal(50u, result.Maximum);
        Assert.Equal(2, hardware.ReadCalls);
    }

    [Fact]
    public void CycleRejectsMonitorWhenAnyAllowedAlternativeExceedsItsMaximum()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 15, maximum: 100);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanCycle(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("brightness"),
            [10, 101]);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal(VcpOperationOutcome.OutOfRange, result.Outcome);
        Assert.Equal(10u, result.Target);
        Assert.Equal(100u, result.Maximum);
    }

    [Fact]
    public void CycleReportsUnreadableAndAbsentTargetsWithoutPlanningWrites()
    {
        var hardware = new TestHardware()
            .AddReading("DISPLAY-A", new VcpReading(VcpCode.Brightness, Ok: false, 0, 0));
        var absent = new SelectedMonitor(
            "Offline",
            new MonitorIdentity("SERIAL-OFF", "Saved Model", 9),
            GdiName: null,
            "Saved Model",
            Present: false);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanCycle(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A"), absent],
            VcpSettingCatalog.Require("brightness"),
            [10, 20]);

        Assert.Empty(plan.Writes);
        Assert.Equal(
            [VcpOperationOutcome.Unreadable, VcpOperationOutcome.Absent],
            plan.PreflightResults.Select(result => result.Outcome));
        Assert.Equal(1, hardware.ReadCalls);
    }

    [Fact]
    public void CycleRejectsCatalogDisabledSettingBeforeAnyHardwareRead()
    {
        var hardware = TestHardware.WithReading("DISPLAY-A", current: 10, maximum: 100);

        var plan = new SettingsAdjustmentPlanner(hardware).PlanCycle(
            [Selected("Desk", "SERIAL-A", "DISPLAY-A")],
            VcpSettingCatalog.Require("contrast"),
            [10, 20]);

        Assert.Empty(plan.Writes);
        Assert.Equal(VcpOperationOutcome.Unsupported, Assert.Single(plan.PreflightResults).Outcome);
        Assert.Equal(0, hardware.ReadCalls);
    }

    private static SelectedMonitor Selected(string alias, string serial, string gdiName) =>
        new(alias, new MonitorIdentity(serial, "Test Model", 1), gdiName, "Test Model", Present: true);

    private sealed class TestHardware : IMonitorHardware
    {
        private readonly Dictionary<string, VcpReading> _readings =
            new(StringComparer.OrdinalIgnoreCase);

        public int ReadCalls { get; private set; }
        public int ReadManyCalls { get; private set; }
        public int WriteCalls { get; private set; }

        public static TestHardware WithReading(string gdiName, uint current, uint maximum)
        {
            return new TestHardware().AddReading(gdiName, current, maximum);
        }

        public TestHardware AddReading(string gdiName, uint current, uint maximum) =>
            AddReading(gdiName, new VcpReading(
                VcpCode.Brightness,
                Ok: true,
                current,
                maximum));

        public TestHardware AddReading(string gdiName, VcpReading reading)
        {
            _readings[gdiName] = reading;
            return this;
        }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => [];

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadCalls++;
            return _readings.TryGetValue(monitor.GdiName, out var reading)
                ? reading with { Code = code }
                : new VcpReading(code, Ok: false, 0, 0);
        }

        public IReadOnlyList<VcpReading> ReadMany(
            MonitorRef monitor,
            IReadOnlyList<byte> codes)
        {
            ReadManyCalls++;
            return codes.Select(code => Read(monitor, code)).ToArray();
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            WriteCalls++;
            return true;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            new(VcpCode.InputSelect, [], FromCapabilitiesString: false);

        public string? GetCapabilitiesString(MonitorRef monitor) => null;
    }
}
