using DdcMux.Core;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

public sealed class Win32MonitorHardwareBatchTests
{
    [Fact]
    public void ReadManyOpensOnceReadsSequentiallyAndClosesAfterAFailedRead()
    {
        var trace = new List<string>();
        using var seam = Ddc.PushTestOperations(
            open: name =>
            {
                trace.Add($"Open:{name}");
                return new IntPtr(42);
            },
            close: handle => trace.Add($"Close:{handle}"),
            tryGetVcp: (IntPtr handle, byte code, out uint current, out uint maximum) =>
            {
                trace.Add($"Read:{code:X2}");
                current = code == VcpCode.Brightness ? 90u : 0u;
                maximum = code == VcpCode.Brightness ? 100u : 0u;
                return code == VcpCode.Brightness;
            });
        var hardware = new Win32MonitorHardware();

        var readings = hardware.ReadMany(
            new MonitorRef(@"\\.\DISPLAY17"),
            [VcpCode.InputSelect, VcpCode.Brightness, VcpCode.InputSelect]);

        Assert.Equal(
            [@"Open:\\.\DISPLAY17", "Read:60", "Read:10", "Read:60", "Close:42"],
            trace);
        Assert.Collection(readings,
            reading => { Assert.Equal(VcpCode.InputSelect, reading.Code); Assert.False(reading.Ok); },
            reading => { Assert.Equal(VcpCode.Brightness, reading.Code); Assert.True(reading.Ok); Assert.Equal(90u, reading.Current); },
            reading => { Assert.Equal(VcpCode.InputSelect, reading.Code); Assert.False(reading.Ok); });
    }
}
