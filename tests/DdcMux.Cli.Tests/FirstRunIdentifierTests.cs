using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

public sealed class FirstRunIdentifierTests
{
    [Fact]
    public void FirstRunIdentifierSuppressesBrightnessFallback()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var noBounds = new SetupMonitor(
            panel.Identity,
            panel.GdiName,
            Bounds: null,
            panel.Primary,
            [17u],
            17);

        using (FirstRun.CreateIdentifier(hardware).Identify(noBounds, 1, 1)) { }

        Assert.Equal(0, hardware.WriteCalls);
    }
}
