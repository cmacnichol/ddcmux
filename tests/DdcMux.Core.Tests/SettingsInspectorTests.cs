using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class SettingsInspectorTests
{
    [Fact]
    public void InspectUsesCatalogOrderAndOneCuratedBatchForEachPresentMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var desk = Selected(hardware.PanelBySerial("1002"), "Desk");
        var offline = new SelectedMonitor(
            "Offline",
            new MonitorIdentity("OFFLINE", "Saved Model", 999),
            GdiName: null,
            "Saved Model",
            Present: false);

        var inspected = new SettingsInspector(hardware).Inspect(
            [desk, offline],
            VcpSettingCatalog.All);

        Assert.Equal(new[] { "Desk", "Offline" }, inspected.Select(monitor => monitor.Alias));
        Assert.Equal(
            VcpSettingCatalog.All
                .Where(setting => setting.AllowedOperations.Contains(ManagedVcpOperation.Inspect))
                .Select(setting => setting.Name),
            inspected[0].Settings.Select(setting => setting.Name));
        Assert.Contains(inspected[0].Settings, setting => setting.Name == "input-select");
        Assert.DoesNotContain(inspected[0].Settings, setting => setting.Name == "power");

        Assert.Equal(1, hardware.ReadManyCalls);
        var batch = Assert.Single(hardware.ReadManyLog);
        Assert.Equal(desk.GdiName, batch.Monitor.GdiName);
        Assert.Equal(inspected[0].Settings.Select(setting => setting.Code), batch.Codes);
        Assert.Equal(inspected[0].Settings.Count, batch.Codes.Count);
        Assert.True(batch.Codes.Count < 256);
    }

    [Fact]
    public void InspectRetainsAbsentMonitorWithDeterministicUnavailableSettingsWithoutHardwareRead()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var offline = new SelectedMonitor(
            "Offline",
            new MonitorIdentity("OFFLINE", "Saved Model", 999),
            GdiName: null,
            "Saved Model",
            Present: false);

        var monitor = Assert.Single(new SettingsInspector(hardware).Inspect(
            [offline],
            VcpSettingCatalog.All));

        Assert.Equal("Offline", monitor.Alias);
        Assert.Equal("OFFLINE", monitor.EdidSerial);
        Assert.Equal("Saved Model", monitor.Model);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.All(monitor.Settings, setting =>
        {
            Assert.False(setting.Readable);
            Assert.Null(setting.Value);
            Assert.Null(setting.Maximum);
            Assert.Equal("Monitor is not connected or is powered off.", setting.Detail);
        });
    }

    [Fact]
    public void InspectPreservesUnreadableEntriesAndTheirCatalogMetadata()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.ReadsToFail = 1;

        var monitor = Assert.Single(new SettingsInspector(hardware).Inspect(
            [Selected(panel, "Desk")],
            VcpSettingCatalog.All));

        var brightness = Assert.Single(monitor.Settings, setting => setting.Name == "brightness");
        Assert.False(brightness.Readable);
        Assert.Null(brightness.Value);
        Assert.Null(brightness.Maximum);
        Assert.True(brightness.WriteEnabled);
        Assert.Equal("The monitor did not answer this setting read.", brightness.Detail);

        var input = Assert.Single(monitor.Settings, setting => setting.Name == "input-select");
        Assert.True(input.Readable);
        Assert.False(input.WriteEnabled);
        Assert.Equal(17u, input.Value);
        Assert.Equal(100u, input.Maximum);
        Assert.Null(input.Detail);
    }

    private static SelectedMonitor Selected(FakeHardware.Panel panel, string alias) =>
        new(alias, panel.Identity, panel.GdiName, panel.Identity.Model, Present: true);
}
