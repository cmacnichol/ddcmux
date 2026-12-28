using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public class DoctorTests
{
    private static CommandContext ContextFor(FakeHardware hw, DdcMuxConfig cfg)
        => new(cfg, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), hw);

    private static DdcMuxConfig HealthyConfig() => new()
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

    [Fact]
    public void HealthyConfigProducesNoProblems()
    {
        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), HealthyConfig()));
        Assert.All(findings, f => Assert.True(f.Ok, f.Detail));
    }

    [Fact]
    public void ReportsAnAliasWhoseSerialIsNotConnected()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1001").Absent = true;

        var findings = DoctorFlow.Check(ContextFor(hw, HealthyConfig()));

        var broken = findings.Single(f => f.Subject == "TopRight");
        Assert.False(broken.Ok);
        Assert.Contains("1001", broken.Detail);
    }

    [Fact]
    public void ReportsAnInputLabelMissingFromSources()
    {
        var cfg = HealthyConfig();
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 16, Label = "Undeclared" });

        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), cfg));

        Assert.Contains(findings, f => !f.Ok && f.Detail.Contains("Undeclared"));
    }

    [Fact]
    public void WarnsWhenASourceIsMappedOnOnlySomeMonitors()
    {
        var cfg = HealthyConfig();
        cfg.Sources.Add("Console");
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 16, Label = "Console" });

        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), cfg));

        // Sometimes intentional, sometimes a typo - so it is reported, not fatal.
        Assert.Contains(findings, f => f.Detail.Contains("Console") && f.Detail.Contains("1 of 3"));
    }

    [Fact]
    public void ReportsASourceThatIsOnNoInput()
    {
        var cfg = HealthyConfig();
        cfg.Sources.Add("Typo");

        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), cfg));

        var finding = Assert.Single(findings, f => !f.Ok);
        Assert.Equal("Typo", finding.Subject);
        Assert.Contains("ddcmux setup", finding.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsASourceThatIsOnTwoInputsOfOneMonitor()
    {
        var cfg = HealthyConfig();
        cfg.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 15, Label = "home" });

        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), cfg));

        var finding = Assert.Single(findings, f => !f.Ok);
        Assert.Equal("TopLeft", finding.Subject);
        Assert.Contains("17 and 15", finding.Detail, StringComparison.Ordinal);
        Assert.Contains("always selects input 17", finding.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsTwoAliasesCollapsingOntoOnePanel()
    {
        var cfg = HealthyConfig();
        cfg.Monitors.Add(new MonitorConfig
        {
            Alias = "Duplicate", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 17, Label = "Home" } }
        });

        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), cfg));

        Assert.Contains(findings, f => !f.Ok
            && f.Detail.Contains("TopLeft") && f.Detail.Contains("Duplicate"));
    }

    [Fact]
    public void ReportsAnEmptyConfigAsSomethingToFix()
    {
        var findings = DoctorFlow.Check(ContextFor(FakeHardware.ThreeMonitorRig(), new DdcMuxConfig()));
        Assert.Contains(findings, f => !f.Ok && f.Detail.Contains("ddcmux setup"));
    }

    [Fact]
    public void CommandIsDiagnosticOnlyAndNeverReadsOrWritesVcp()
    {
        var originalConsole = AnsiConsole.Console;
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware, HealthyConfig());

        try
        {
            AnsiConsole.Record();

            var exit = DoctorCommand.Run(
                new ParsedArgs("doctor", [], false, false, false),
                context);

            Assert.Equal(ExitCode.Ok, exit);
            Assert.Equal(1, hardware.EnumerateCalls);
            Assert.Equal(0, hardware.ReadCalls);
            Assert.Equal(0, hardware.WriteCalls);
            Assert.False(File.Exists(context.ConfigPath));
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }
}
