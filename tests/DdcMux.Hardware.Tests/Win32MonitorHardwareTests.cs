using DdcMux.Core;

namespace DdcMux.Hardware.Tests;

[Collection("DDC/CI hardware")]
public class Win32MonitorHardwareTests
{
    private static readonly IMonitorHardware Hw = new Win32MonitorHardware();

    [MonitorHardwareFact]
    public void EnumeratesMonitorsWithIdentityAndGeometry()
    {
        var monitors = Hw.Enumerate();

        Assert.All(monitors, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.Identity.EdidSerial));
            Assert.False(string.IsNullOrWhiteSpace(m.GdiName));
            Assert.True(m.Identity.Uid > 0);
            Assert.NotNull(m.Bounds);
            Assert.True(m.Bounds!.Value.Width > 0);
        });

        Assert.Single(monitors, m => m.Primary);
        var serials = monitors.Select(m => m.Identity.EdidSerial).ToList();
        Assert.Equal(serials.Count, serials.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [MonitorHardwareFact]
    public void EnumerationCostIsWithinTheMeasuredBudget()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Hw.Enumerate();
        sw.Stop();

        // Measured ~16ms warm; 500ms is generous headroom for a cold registry read.
        Assert.True(sw.ElapsedMilliseconds < 500, $"enumeration took {sw.ElapsedMilliseconds}ms");
    }

    [MonitorHardwareFact]
    public void ReadsThroughTheSeam()
    {
        var monitors = Hw.Enumerate();

        var reading = Hw.Read(monitors[0].Ref, VcpCode.InputSelect);
        Assert.True(reading.Ok);
        Assert.Equal(VcpCode.InputSelect, reading.Code);
        Assert.True(reading.Current > 0);
    }

    [Fact]
    public void ReadFromAnUnknownMonitorReportsNotOkRatherThanThrowing()
    {
        var reading = Hw.Read(new MonitorRef(@"\\.\DISPLAY99"), VcpCode.InputSelect);
        Assert.False(reading.Ok);
        Assert.False(Hw.Write(new MonitorRef(@"\\.\DISPLAY99"), VcpCode.Brightness, 50));
    }

    [MonitorHardwareFact]
    public void WritesBrightnessThroughTheSeamAndRestores()
    {
        var monitors = Hw.Enumerate();

        var reference = monitors[0].Ref;
        var original = Hw.Read(reference, VcpCode.Brightness);
        Assert.True(original.Ok);

        var target = BrightnessTestSafety.SelectTarget(original.Current, original.Maximum);

        BrightnessTestSafety.Run(
            original.Current,
            exercise: () =>
            {
                Assert.True(Hw.Write(reference, VcpCode.Brightness, target));
                Assert.Equal(target, Hw.Read(reference, VcpCode.Brightness).Current);
            },
            tryRestore: () => Hw.Write(reference, VcpCode.Brightness, original.Current),
            tryRead: () =>
            {
                var restored = Hw.Read(reference, VcpCode.Brightness);
                return (restored.Ok, restored.Current);
            });
    }

    [MonitorHardwareFact]
    public void ReportsSupportedInputsAsInferredNotFromCapabilities()
    {
        var monitors = Hw.Enumerate();

        var caps = Hw.GetSupportedInputs(monitors[0].Ref);
        Assert.Equal(VcpCode.InputSelect, caps.Code);
        Assert.NotEmpty(caps.SupportedValues);
        // Phase 1A infers from the maximum value; Phase 1B parses the capabilities string.
        Assert.False(caps.FromCapabilitiesString);
    }

    [MonitorHardwareFact]
    public void DoesNotCacheEnumerationBetweenCalls()
    {
        // Handles and GDI names go stale on a topology change, so every call must re-enumerate.
        Assert.NotSame(Hw.Enumerate(), Hw.Enumerate());
    }
}
