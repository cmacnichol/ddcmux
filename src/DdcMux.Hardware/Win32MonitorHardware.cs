using DdcMux.Core;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware;

/// <summary>
/// Production IMonitorHardware. Joins CCD topology (live GDI name plus monitor device path) to
/// registry EDID identity on the device instance, then talks DDC/CI through dxva2.
///
/// Deliberately caches nothing. GDI names and monitor handles both go stale on a topology change,
/// and enumeration costs only ~16ms - far less than the correctness risk of a stale cache, which
/// is where the previous implementation's defects lived.
///
/// Deliberately sequential. DDC/CI serialises globally (measured 0.99x for 3 parallel monitors),
/// so concurrency would add risk for no gain.
/// </summary>
public sealed class Win32MonitorHardware : IMonitorHardware
{
    /// <summary>Standard MCCS input-select values, used when capabilities are unavailable.</summary>
    private static readonly uint[] StandardInputs = [15, 16, 17, 18];

    public IReadOnlyList<DiscoveredMonitor> Enumerate()
    {
        var paths = Ccd.EnumeratePaths();
        if (paths.Length == 0) return [];

        var screens = new Dictionary<string, MonitorEnum.ScreenInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var screen in MonitorEnum.EnumerateScreens())
            screens[screen.GdiName] = screen;

        var result = new List<DiscoveredMonitor>(paths.Length);
        foreach (var path in paths)
        {
            var info = EdidRegistry.Find(path.DevicePath) ?? default;

            // Prefer the EDID model name; fall back to the friendly name from the display path.
            var model = !string.IsNullOrWhiteSpace(info.Model) ? info.Model : path.Friendly;

            ScreenBounds? bounds = null;
            var primary = false;
            if (screens.TryGetValue(path.GdiName, out var screen))
            {
                bounds = screen.Bounds;
                primary = screen.Primary;
            }

            result.Add(new DiscoveredMonitor(
                new MonitorIdentity(info.Serial ?? "", model, path.Uid),
                path.GdiName, path.Friendly, path.DevicePath, bounds, primary));
        }
        return result;
    }

    public VcpReading Read(MonitorRef monitor, byte code)
    {
        var handle = Ddc.Open(monitor.GdiName);
        if (handle == IntPtr.Zero) return new VcpReading(code, false, 0, 0);

        try
        {
            return Ddc.TryGetVcp(handle, code, out var current, out var maximum)
                ? new VcpReading(code, true, current, maximum)
                : new VcpReading(code, false, 0, 0);
        }
        finally { Ddc.Close(handle); }
    }

    public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
    {
        var readings = new List<VcpReading>(codes.Count);
        var handle = Ddc.Open(monitor.GdiName);
        if (handle == IntPtr.Zero)
        {
            foreach (var code in codes)
                readings.Add(new VcpReading(code, false, 0, 0));
            return readings;
        }

        try
        {
            foreach (var code in codes)
            {
                readings.Add(Ddc.TryGetVcp(handle, code, out var current, out var maximum)
                    ? new VcpReading(code, true, current, maximum)
                    : new VcpReading(code, false, 0, 0));
            }
            return readings;
        }
        finally { Ddc.Close(handle); }
    }

    public bool Write(MonitorRef monitor, byte code, uint value)
    {
        var handle = Ddc.Open(monitor.GdiName);
        if (handle == IntPtr.Zero) return false;

        try { return Ddc.TrySetVcp(handle, code, value); }
        finally { Ddc.Close(handle); }
    }

    /// <summary>
    /// Phase 1A infers the input list from VCP 60's maximum value. Capabilities-string parsing
    /// (CapabilitiesRequestAndCapabilitiesReply) lands in Phase 1B with the setup wizard, because
    /// the string is slow to fetch and inconsistent between vendors.
    /// </summary>
    public InputCaps GetSupportedInputs(MonitorRef monitor)
    {
        var reading = Read(monitor, VcpCode.InputSelect);
        if (!reading.Ok) return new InputCaps(VcpCode.InputSelect, [], false);

        var values = new List<uint>();
        foreach (var candidate in StandardInputs)
            if (reading.Maximum == 0 || candidate <= reading.Maximum) values.Add(candidate);

        // Whatever the panel currently reports is certainly valid, even if outside the standard set.
        if (!values.Contains(reading.Current)) values.Add(reading.Current);
        values.Sort();

        return new InputCaps(VcpCode.InputSelect, values, FromCapabilitiesString: false);
    }

    /// <summary>
    /// SLOW - seconds per monitor, because the panel scans its own feature set. Only 'ddcmux setup'
    /// calls this, and only once per monitor. Never call it from a switching command.
    /// </summary>
    public string? GetCapabilitiesString(MonitorRef monitor)
    {
        var handle = Ddc.Open(monitor.GdiName);
        if (handle == IntPtr.Zero) return null;

        try { return DdcCapabilities.TryGet(handle, out var capabilities) ? capabilities : null; }
        finally { Ddc.Close(handle); }
    }
}
