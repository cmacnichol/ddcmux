using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

/// <summary>
/// Creates real windows. Writes nothing to hardware except through the brightness fallback, which
/// restores itself. Safe to run on any Windows desktop session.
/// </summary>
[Collection("DDC/CI hardware")]
public class OverlayTests
{
    private const uint Orange = 0x0020A5FF; // COLORREF is 0x00BBGGRR

    [InteractiveDesktopFact]
    public void ShowsAndClosesWithoutLeakingTheWindow()
    {
        var handle = Overlay.Show(new ScreenBounds(0, 0, 400, 300), Orange);
        Assert.NotNull(handle);

        using (handle)
        {
            Assert.Equal(1, Overlay.OpenCount);
            handle.Dispose();

            // The pump thread exits on WM_CLOSE; give it a moment before asserting.
            for (var i = 0; i < 50 && Overlay.OpenCount > 0; i++) Thread.Sleep(20);
            Assert.Equal(0, Overlay.OpenCount);
        }
    }

    [InteractiveDesktopFact]
    public void DisposingTwiceIsHarmless()
    {
        var handle = Overlay.Show(new ScreenBounds(0, 0, 400, 300), Orange);
        Assert.NotNull(handle);

        using (handle)
        {
            handle.Dispose();
            handle.Dispose();

            for (var i = 0; i < 50 && Overlay.OpenCount > 0; i++) Thread.Sleep(20);
            Assert.Equal(0, Overlay.OpenCount);
        }
    }

    [InteractiveDesktopFact]
    public void AFailedClosePostStillClosesThroughTheOwnerThread()
    {
        IDisposable? handle = null;
        try
        {
            Overlay.FailClosePostForTesting = true;
            handle = Overlay.Show(new ScreenBounds(0, 0, 200, 200), Orange);
            Assert.NotNull(handle);

            Assert.Equal(1, Overlay.OpenCount);
            handle.Dispose();

            for (var i = 0; i < 100 && Overlay.OpenCount > 0; i++) Thread.Sleep(20);
            Assert.Equal(0, Overlay.OpenCount);
        }
        finally
        {
            Overlay.FailClosePostForTesting = false;
            handle?.Dispose();
        }
    }

    [InteractiveDesktopFact]
    public void ManyShowHideCyclesDoNotAccumulate()
    {
        // Registering the window class more than once fails; the implementation must register
        // exactly once for the process.
        for (var i = 0; i < 10; i++)
        {
            var handle = Overlay.Show(new ScreenBounds(0, 0, 200, 200), Orange);
            Assert.NotNull(handle);
            using (handle) { }
        }

        for (var i = 0; i < 50 && Overlay.OpenCount > 0; i++) Thread.Sleep(20);
        Assert.Equal(0, Overlay.OpenCount);
    }

    [BrightnessHardwareFact]
    public void AnExercisableMonitorPerformsAndRestoresARealBrightnessFlash()
    {
        var hardware = new RecordingHardware(new Win32MonitorHardware());
        Assert.True(HardwareTestEnvironment.TryFindExercisableBrightness(
            hardware,
            out var monitor,
            out var before));
        var withoutBounds = new SetupMonitor(
            monitor.Identity, monitor.GdiName, Bounds: null, monitor.Primary, [17u], 17);

        var writesBeforeIdentify = hardware.Writes.Count;
        var readsBeforeIdentify = hardware.Reads.Count;
        var handle = new BrightnessFlashIdentifier(hardware).Identify(withoutBounds, 1, 1);
        var status = Assert.IsAssignableFrom<IIdentificationStatus>(handle);
        var writesBeforeDispose = hardware.Writes.Count;
        var readsBeforeDispose = hardware.Reads.Count;
        try
        {
            Assert.True(status.IsActive);
        }
        finally
        {
            handle.Dispose();
        }

        Assert.False(status.IsActive);
        var serial = monitor.Identity.EdidSerial;
        var targetWrite = Assert.Single(
            hardware.Writes
                .Skip(writesBeforeIdentify)
                .Take(writesBeforeDispose - writesBeforeIdentify));
        Assert.Equal(serial, targetWrite.Serial, ignoreCase: true);
        Assert.Equal(VcpCode.Brightness, targetWrite.Code);
        Assert.NotEqual(before.Current, targetWrite.Value);
        Assert.NotEqual(0u, targetWrite.Value);
        Assert.Contains(
            hardware.Reads
                .Skip(readsBeforeIdentify)
                .Take(readsBeforeDispose - readsBeforeIdentify),
            read => string.Equals(read.Serial, serial, StringComparison.OrdinalIgnoreCase) &&
                read.Reading.Ok &&
                read.Reading.Current == targetWrite.Value);

        var restoreWrite = Assert.Single(hardware.Writes.Skip(writesBeforeDispose));
        Assert.Equal(serial, restoreWrite.Serial, ignoreCase: true);
        Assert.Equal(VcpCode.Brightness, restoreWrite.Code);
        Assert.Equal(before.Current, restoreWrite.Value);
        Assert.Contains(
            hardware.Reads.Skip(readsBeforeDispose),
            read => string.Equals(read.Serial, serial, StringComparison.OrdinalIgnoreCase) &&
                read.Reading.Ok &&
                read.Reading.Current == before.Current);
    }

    private sealed class RecordingHardware(IMonitorHardware inner) : IMonitorHardware
    {
        private Dictionary<string, string> _serialByGdiName =
            new(StringComparer.OrdinalIgnoreCase);

        public List<(string Serial, byte Code, uint Value)> Writes { get; } = [];
        public List<(string Serial, VcpReading Reading)> Reads { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            var monitors = inner.Enumerate();
            _serialByGdiName = monitors.ToDictionary(
                monitor => monitor.GdiName,
                monitor => monitor.Identity.EdidSerial,
                StringComparer.OrdinalIgnoreCase);
            return monitors;
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            var reading = inner.Read(monitor, code);
            Reads.Add((Serial(monitor), reading));
            return reading;
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = inner.ReadMany(monitor, codes);
            foreach (var reading in readings)
                Reads.Add((Serial(monitor), reading));
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Writes.Add((Serial(monitor), code, value));
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);

        private string Serial(MonitorRef monitor) =>
            _serialByGdiName.TryGetValue(monitor.GdiName, out var serial)
                ? serial
                : "";
    }
}
