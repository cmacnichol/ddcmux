using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class ConfiguredMonitorSelectorTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("Desk", true)]
    public void RequiresExactlyOneAliasOrAll(string? alias, bool all)
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(Config(("Desk", "1002")), alias, all));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void RejectsUnknownAliasBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(Config(("Desk", "1002")), "Unknown", all: false));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void RejectsBlankConfiguredSerialBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", ""));

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(config, alias: null, all: true));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void RejectsDuplicateConfiguredSerialBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", "1002"), ("Side", "1002"));

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(config, alias: null, all: true));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void RejectsDuplicateConfiguredAliasesBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", "1002"), ("dEsK", "1001"));

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(config, alias: null, all: true));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void RejectsAmbiguousNamedAliasBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", "1002"), ("dEsK", "1001"));

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(config, alias: "desk", all: false));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    [Fact]
    public void AllUsesConfiguredOrderAndExcludesUnconfiguredLiveMonitors()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Wide", "DEMO000001"), ("Desk", "1002"));

        var selected = new ConfiguredMonitorSelector(hardware).Select(config, alias: null, all: true);

        Assert.Equal(["Wide", "Desk"], selected.Select(monitor => monitor.Alias));
        Assert.Equal(["DEMO000001", "1002"], selected.Select(monitor => monitor.Identity.EdidSerial));
        Assert.Equal(1, hardware.EnumerateCalls);
    }

    [Fact]
    public void AliasSelectionIsCaseInsensitiveAndUsesLiveIdentityAndGdiName()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", "1002"), ("Wide", "DEMO000001"));

        var selected = Assert.Single(new ConfiguredMonitorSelector(hardware)
            .Select(config, "dEsK", all: false));

        Assert.Equal("Desk", selected.Alias);
        Assert.Equal(new MonitorIdentity("1002", "Q27G2G4", 268), selected.Identity);
        Assert.Equal(@"\\.\DISPLAY17", selected.GdiName);
        Assert.Equal("Q27G2G4", selected.Model);
        Assert.True(selected.Present);
        Assert.Equal(1, hardware.EnumerateCalls);
    }

    [Fact]
    public void AllRetainsAbsentConfiguredMonitorsWithTheirSavedIdentity()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = Config(("Desk", "1002"), ("Offline", "OFFLINE"));
        config.Monitors[1].Model = "Saved Panel";
        config.Monitors[1].Uid = 77;

        var selected = new ConfiguredMonitorSelector(hardware).Select(config, alias: null, all: true);

        var offline = selected[1];
        Assert.Equal("Offline", offline.Alias);
        Assert.Equal(new MonitorIdentity("OFFLINE", "Saved Panel", 77), offline.Identity);
        Assert.Null(offline.GdiName);
        Assert.Equal("Saved Panel", offline.Model);
        Assert.False(offline.Present);
    }

    [Fact]
    public void RejectsDuplicateLiveEdidSerials()
    {
        var hardware = new FakeHardware()
            .Add(Panel("SERIAL", "Live A", 1, @"\\.\DISPLAY1"))
            .Add(Panel("serial", "Live B", 2, @"\\.\DISPLAY2"));

        Assert.Throws<ConfigException>(() => new ConfiguredMonitorSelector(hardware)
            .Select(Config(("Desk", "SERIAL")), alias: null, all: true));

        Assert.Equal(1, hardware.EnumerateCalls);
    }

    private static DdcMuxConfig Config(params (string Alias, string Serial)[] monitors)
        => new()
        {
            Monitors =
            [
                .. monitors.Select(monitor => new MonitorConfig
                {
                    Alias = monitor.Alias,
                    EdidSerial = monitor.Serial,
                    Model = $"Saved {monitor.Alias}",
                    Uid = 99
                })
            ]
        };

    private static FakeHardware.Panel Panel(string serial, string model, uint uid, string gdiName)
        => new()
        {
            Identity = new MonitorIdentity(serial, model, uid),
            GdiName = gdiName
        };
}
