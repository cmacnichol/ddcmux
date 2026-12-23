using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public class FakeHardwareTests
{
    [Fact]
    public void ReferenceRigMatchesTheRealMachine()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var monitors = hw.Enumerate();

        Assert.Equal(3, monitors.Count);
        Assert.Equal(new[] { "1002", "1001", "DEMO000001" },
                     monitors.Select(m => m.Identity.EdidSerial));
        Assert.Single(monitors.Where(m => m.Primary));
        Assert.Equal(17u, hw.Read(monitors[0].Ref, VcpCode.InputSelect).Current);
        Assert.Equal(15u, hw.Read(monitors[1].Ref, VcpCode.InputSelect).Current);
    }

    [Fact]
    public void AbsentPanelIsNotEnumeratedAndReadsFail()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").Absent = true;

        Assert.Equal(2, hw.Enumerate().Count);
        Assert.False(hw.Read(new MonitorRef(@"\\.\DISPLAY17"), VcpCode.InputSelect).Ok);
    }

    [Fact]
    public void DroppedWriteIsAcknowledgedButHasNoEffect()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.WritesToDrop = 1;
        var reference = new MonitorRef(panel.GdiName);

        Assert.True(hw.Write(reference, VcpCode.Brightness, 50));
        Assert.Equal(90u, hw.Read(reference, VcpCode.Brightness).Current);

        Assert.True(hw.Write(reference, VcpCode.Brightness, 50));
        Assert.Equal(50u, hw.Read(reference, VcpCode.Brightness).Current);
    }

    [Fact]
    public void CodeThatNeverTakesIsAcknowledgedButLeavesTheCurrentValueUnchanged()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.CodesThatNeverTake.Add(VcpCode.Brightness);
        var reference = new MonitorRef(panel.GdiName);

        Assert.True(hw.Write(reference, VcpCode.Brightness, 50));
        Assert.Equal(90u, hw.Read(reference, VcpCode.Brightness).Current);
    }

    [Fact]
    public void FailedReadsReportNotOkRatherThanAWrongValue()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.ReadsToFail = 2;
        var reference = new MonitorRef(panel.GdiName);

        Assert.False(hw.Read(reference, VcpCode.InputSelect).Ok);
        Assert.False(hw.Read(reference, VcpCode.InputSelect).Ok);
        Assert.True(hw.Read(reference, VcpCode.InputSelect).Ok);
    }

    [Fact]
    public void ReadManyPreservesRequestedOrderAndFailedReadingsInOneRecordedBatch()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.ReadsToFail = 1;

        var readings = hardware.ReadMany(
            new MonitorRef(panel.GdiName),
            [VcpCode.InputSelect, VcpCode.Brightness, VcpCode.InputSelect]);

        Assert.Collection(readings,
            reading => { Assert.Equal(VcpCode.InputSelect, reading.Code); Assert.False(reading.Ok); },
            reading => { Assert.Equal(VcpCode.Brightness, reading.Code); Assert.True(reading.Ok); Assert.Equal(90u, reading.Current); },
            reading => { Assert.Equal(VcpCode.InputSelect, reading.Code); Assert.True(reading.Ok); Assert.Equal(17u, reading.Current); });
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Single(hardware.ReadManyLog);
        Assert.Equal(new byte[] { VcpCode.InputSelect, VcpCode.Brightness, VcpCode.InputSelect }, hardware.ReadManyLog[0].Codes);
        Assert.Equal(0, hardware.ParallelReadManyCalls);
    }

    [Fact]
    public void ReadManyDoesNotUseTheSingleReadEntryPoint()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var reference = new MonitorRef(hardware.PanelBySerial("1002").GdiName);

        hardware.ReadMany(reference, [VcpCode.InputSelect, VcpCode.Brightness]);

        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void TransientReadReportsAValueNobodyWrote()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.TransientReads.Enqueue(15);
        var reference = new MonitorRef(panel.GdiName);

        Assert.Equal(15u, hw.Read(reference, VcpCode.InputSelect).Current);
        Assert.Equal(17u, hw.Read(reference, VcpCode.InputSelect).Current);
    }

    [Fact]
    public void AutoReturnAcceptsTheWriteThenRevertsOnItsOwn()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var panel = hw.PanelBySerial("1002");
        panel.AutoReturn = (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 2);
        var reference = new MonitorRef(panel.GdiName);

        hw.Write(reference, VcpCode.InputSelect, 18);
        Assert.Equal(18u, hw.Read(reference, VcpCode.InputSelect).Current);
        Assert.Equal(18u, hw.Read(reference, VcpCode.InputSelect).Current);
        Assert.Equal(17u, hw.Read(reference, VcpCode.InputSelect).Current);
    }

    [Fact]
    public void WriteLogRecordsEveryAttemptForRetryAssertions()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var reference = new MonitorRef(@"\\.\DISPLAY17");

        hw.Write(reference, VcpCode.Brightness, 40);
        hw.Write(reference, VcpCode.Brightness, 40);

        Assert.Equal(2, hw.WriteLog.Count);
        Assert.All(hw.WriteLog, w => Assert.Equal(VcpCode.Brightness, w.Code));
    }

    [Fact]
    public void CapabilitiesDefaultToNullAndAreCounted()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        Assert.Null(hardware.GetCapabilitiesString(new MonitorRef(panel.GdiName)));
        Assert.Equal(1, hardware.CapabilitiesCalls);
    }

    [Fact]
    public void ACapabilitiesStringIsReturnedWhenProgrammed()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.Capabilities = "(vcp(60(0F 11 12)))";

        Assert.Equal("(vcp(60(0F 11 12)))", hardware.GetCapabilitiesString(new MonitorRef(panel.GdiName)));
    }

    [Fact]
    public void AnAbsentPanelHasNoCapabilities()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.Capabilities = "(vcp(60(0F 11 12)))";
        panel.Absent = true;

        Assert.Null(hardware.GetCapabilitiesString(new MonitorRef(panel.GdiName)));
    }
}
