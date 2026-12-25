using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

public sealed class CycleCommandTests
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

    private static CommandContext ContextFor(FakeHardware hw) =>
        new(RigConfig(), Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), hw);

    [Fact]
    public void BareArgumentsCycleToTheNextSourceAndProduceAReport()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var parsed = ArgParser.Parse([]);
        var context = ContextFor(hardware);

        var report = CycleFlow.Cycle(context, verify: false);

        Assert.False(parsed.Help);
        Assert.False(report.AnyFailed);
        Assert.Equal("Work", context.Config.DesiredSource);
        Assert.Equal(18u, hardware.PanelBySerial("1002").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void RepeatedCyclingGetsPastASourceThatIsOnNoInput()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);
        context.Config.Sources.Insert(1, "Typo");
        var selected = new List<string?>();

        for (var press = 0; press < 3; press++)
        {
            CycleFlow.Cycle(context, verify: false);
            selected.Add(context.Config.DesiredSource);
        }

        Assert.Equal(["Work", "Home", "Work"], selected);
    }

    [Theory]
    [InlineData("--no-verify")]
    [InlineData("--json")]
    public void AStandaloneOptionStillSelectsTheCycleCommand(string option)
    {
        var parsed = ArgParser.Parse([option]);

        Assert.Null(parsed.Command);
        Assert.False(parsed.Help);
    }

    [Fact]
    public void CycleDefaultsToFirstSourceWhenEveryPanelIsUnreadable()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 50;
        hardware.PanelBySerial("1001").ReadsToFail = 50;
        hardware.PanelBySerial("DEMO000001").ReadsToFail = 50;
        var context = ContextFor(hardware);

        var report = CycleFlow.Cycle(context, verify: false);

        Assert.False(report.AnyFailed);
        Assert.Equal("Home", context.Config.DesiredSource);
        Assert.Equal(17u, hardware.PanelBySerial("1002").Values[VcpCode.InputSelect]);
    }
}
