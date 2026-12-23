using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class MonitorResolverTests
{
    private static DdcMuxConfig ConfigForRig() => new()
    {
        Sources = { "Home", "Work" },
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft",  EdidSerial = "1002", Model = "Q27G2G4", Uid = 268 },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264 },
            new MonitorConfig { Alias = "Main",     EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256 }
        }
    };

    private static MonitorResolver ResolverFor(FakeHardware hw, DdcMuxConfig? cfg = null)
        => new(hw, cfg ?? ConfigForRig());

    [Fact]
    public void ResolvesByConfiguredAlias()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.Equal("1002", r.Resolve("TopLeft").Identity.EdidSerial);
        Assert.Equal("1002", r.Resolve("topleft").Identity.EdidSerial);
    }

    [Fact]
    public void ResolvesByEdidSerial()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.Equal("TopRight", ConfigForRig().FindBySerial(r.Resolve("1001").Identity.EdidSerial)!.Alias);
    }

    [Fact]
    public void ResolvesByLiveGdiNameWithAndWithoutMonitorSuffix()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.Equal("1002", r.Resolve(@"\\.\DISPLAY17").Identity.EdidSerial);
        Assert.Equal("1002", r.Resolve(@"\\.\DISPLAY17\Monitor0").Identity.EdidSerial);
    }

    [Fact]
    public void RejectsGdiNamesWithMalformedMonitorSuffixes()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());

        Assert.Throws<MonitorResolutionException>(() => r.Resolve(@"\\.\DISPLAY17\Monitor9"));
        Assert.Throws<MonitorResolutionException>(() => r.Resolve(@"\\.\DISPLAY17\Monitor0\extra"));
    }

    [Fact]
    public void ResolvesByModelOnlyWhenUnambiguous()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.Equal("DEMO000001", r.Resolve("Odyssey G95NC").Identity.EdidSerial);
    }

    [Fact]
    public void ThrowsOnAmbiguousModelNamingBothCandidates()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        var ex = Assert.Throws<MonitorResolutionException>(() => r.Resolve("Q27G2G4"));

        Assert.Contains("1002", ex.Message);
        Assert.Contains("1001", ex.Message);
        Assert.Contains("2", ex.Message);
    }

    [Fact]
    public void ThrowsOnUnknownTokenAndListsWhatIsConnected()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        var ex = Assert.Throws<MonitorResolutionException>(() => r.Resolve("NotARealMonitor"));

        Assert.Contains("NotARealMonitor", ex.Message);
        Assert.Contains("1002", ex.Message);
        Assert.Contains("TopLeft", ex.Message);
    }

    [Fact]
    public void NeverSilentlyFallsBackToAnotherPanel()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.Throws<MonitorResolutionException>(() => r.Resolve(@"\\.\DISPLAY99"));
        Assert.Throws<MonitorResolutionException>(() => r.Resolve("TotallyBogusMonitorName"));
    }

    [Fact]
    public void AliasPointingAtDisconnectedSerialThrowsExplainingWhy()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").Absent = true;

        var ex = Assert.Throws<MonitorResolutionException>(() => ResolverFor(hw).Resolve("TopLeft"));

        Assert.Contains("TopLeft", ex.Message);
        Assert.Contains("1002", ex.Message);
        Assert.Contains("not currently connected", ex.Message);
    }

    [Fact]
    public void TryResolveReportsFailureWithoutThrowing()
    {
        var r = ResolverFor(FakeHardware.ThreeMonitorRig());
        Assert.False(r.TryResolve("nope", out _));
        Assert.True(r.TryResolve("TopLeft", out var m));
        Assert.Equal("1002", m.Identity.EdidSerial);
    }

    [Fact]
    public void EnumeratesHardwareOnlyOncePerResolver()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var r = ResolverFor(hw);

        r.Resolve("TopLeft");
        r.Resolve("TopRight");
        r.Resolve("Main");

        Assert.Equal(1, hw.EnumerateCalls);
    }

    [Fact]
    public void ThrowsWhenNoMonitorsAreConnectedAtAll()
    {
        var hw = new FakeHardware();
        var ex = Assert.Throws<MonitorResolutionException>(() => ResolverFor(hw).Resolve("TopLeft"));
        Assert.Contains("No active monitors", ex.Message);
    }

    [Theory]
    [InlineData("Main")]
    [InlineData("DEMO000001")]
    public void RefusesAnAliasOrSerialThatSeveralLivePanelsShare(string token)
    {
        var hw = FakeHardware.ThreeMonitorRig().Add(new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("DEMO000001", "Other", 900),
            GdiName = @"\\.\DISPLAY99"
        });

        var ex = Assert.Throws<MonitorResolutionException>(() => ResolverFor(hw).Resolve(token));

        Assert.Contains("ambiguous", ex.Message);
        Assert.Contains(@"\\.\DISPLAY19", ex.Message);
        Assert.Contains(@"\\.\DISPLAY99", ex.Message);
        Assert.Equal(900u, ResolverFor(hw).Resolve(@"\\.\DISPLAY99").Identity.Uid);
    }
}
