using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class PowerPlannerTests
{
    [Fact]
    public void OffPlansAcknowledgementOnlyD6TargetFourWithoutAPrerequisiteRead()
    {
        var hardware = new FakeHardware();

        var plan = new PowerPlanner(hardware).Plan(PowerAction.Off, [Selected("Desk", "DISPLAY-A")]);

        var write = Assert.Single(plan.Writes);
        Assert.Equal("Desk", write.Alias);
        Assert.Equal("power", write.Setting);
        Assert.Equal(0xD6, write.Code);
        Assert.Equal(4u, write.Target);
        Assert.Null(write.CurrentValue);
        Assert.Equal(VerificationPolicy.AcknowledgementOnly, write.Verification);
        Assert.Empty(plan.PreflightResults);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void OnFailsClosedWithTheTargetRecordedWhenD6HasNoApprovedSettlePolicy()
    {
        var hardware = new FakeHardware();

        var plan = new PowerPlanner(hardware).Plan(PowerAction.On, [Selected("Desk", "DISPLAY-A")]);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal(VcpOperationOutcome.Unsupported, result.Outcome);
        Assert.Equal(1u, result.Target);
        Assert.Contains("character", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void ToggleFromD6OnPlansAcknowledgementOnlyOff()
    {
        var hardware = Hardware("DISPLAY-A", current: 1);

        var plan = new PowerPlanner(hardware).Plan(PowerAction.Toggle, [Selected("Desk", "DISPLAY-A")]);

        var write = Assert.Single(plan.Writes);
        Assert.Equal(1u, write.CurrentValue);
        Assert.Equal(4u, write.Target);
        Assert.Equal(VerificationPolicy.AcknowledgementOnly, write.Verification);
        Assert.Empty(plan.PreflightResults);
        Assert.Equal(1, hardware.ReadCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    public void ToggleFromEveryOtherReadableD6StateFailsClosedTowardOnUntilCharacterized(uint current)
    {
        var hardware = Hardware("DISPLAY-A", current);

        var plan = new PowerPlanner(hardware).Plan(PowerAction.Toggle, [Selected("Desk", "DISPLAY-A")]);

        Assert.Empty(plan.Writes);
        var result = Assert.Single(plan.PreflightResults);
        Assert.Equal(VcpOperationOutcome.Unsupported, result.Outcome);
        Assert.Equal(current, result.Before);
        Assert.Equal(1u, result.Target);
        Assert.Contains("character", result.Detail!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, hardware.ReadCalls);
    }

    [Fact]
    public void ToggleReturnsPartialPreflightErrorsWhilePlanningEachSafeOffWrite()
    {
        var hardware = Hardware("DISPLAY-A", current: 1)
            .Add(new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("SERIAL-B", "Test Panel", 2),
                GdiName = "DISPLAY-B",
                ReadsToFail = 1
            });
        var absent = new SelectedMonitor(
            "Offline", new MonitorIdentity("SERIAL-C", "Test Panel", 3), null, "Test Panel", Present: false);

        var plan = new PowerPlanner(hardware).Plan(PowerAction.Toggle,
            [Selected("Desk", "DISPLAY-A"), Selected("Unreadable", "DISPLAY-B"), absent]);

        var write = Assert.Single(plan.Writes);
        Assert.Equal("Desk", write.Alias);
        Assert.Equal(4u, write.Target);
        Assert.Equal(
            [VcpOperationOutcome.Unreadable, VcpOperationOutcome.Absent],
            plan.PreflightResults.Select(result => result.Outcome));
        Assert.Equal(2, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PublicPowerApiHasNoHardOffActionAndEveryPlannedWriteUsesOnlyD6TargetsOneOrFour()
    {
        var hardware = Hardware("DISPLAY-A", current: 1)
            .Add(new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("SERIAL-B", "Test Panel", 2),
                GdiName = "DISPLAY-B"
            });
        hardware.PanelBySerial("SERIAL-B").Values[0xD6] = 1;
        var planner = new PowerPlanner(hardware);
        SelectedMonitor[] monitors = [Selected("Desk", "DISPLAY-A"), Selected("Studio", "DISPLAY-B")];

        var plans = new[]
        {
            planner.Plan(PowerAction.Off, monitors),
            planner.Plan(PowerAction.Toggle, monitors)
        };

        Assert.Equal(["On", "Off", "Toggle"], Enum.GetNames<PowerAction>());
        Assert.All(plans.SelectMany(plan => plan.Writes), write =>
        {
            Assert.Equal(0xD6, write.Code);
            Assert.Contains(write.Target, new uint[] { 1, 4 });
        });
    }

    [Fact]
    public void UndefinedPowerActionFailsClosedBeforeReadingOrPlanningAWrIte()
    {
        var hardware = Hardware("DISPLAY-A", current: 1);

        var exception = Assert.Throws<ConfigException>(() => new PowerPlanner(hardware).Plan(
            (PowerAction)99, [Selected("Desk", "DISPLAY-A")]));

        Assert.Equal("Unknown managed power action '99'.", exception.Message);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    private static FakeHardware Hardware(string gdiName, uint current)
    {
        var hardware = new FakeHardware().Add(new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("SERIAL-A", "Test Panel", 1),
            GdiName = gdiName
        });
        hardware.PanelBySerial("SERIAL-A").Values[0xD6] = current;
        return hardware;
    }

    private static SelectedMonitor Selected(string alias, string gdiName) =>
        new(alias, new MonitorIdentity($"SERIAL-{alias}", "Test Panel", 1), gdiName, "Test Panel", Present: true);
}
