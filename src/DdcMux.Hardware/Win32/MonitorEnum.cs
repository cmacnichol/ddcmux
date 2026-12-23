using System.Runtime.InteropServices;
using DdcMux.Core;

namespace DdcMux.Hardware.Win32;

/// <summary>Windows HMONITOR enumeration and geometry interop.</summary>
public static partial class MonitorEnum
{
    private const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    // This must remain a Unicode 104-byte MONITORINFOEX (40 bytes of fields + 32 UTF-16 chars).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    /// <summary>Desktop geometry for every display, keyed by GDI device name.</summary>
    public static ScreenInfo[] EnumerateScreens()
    {
        if (!OperatingSystem.IsWindows()) return [];

        var list = new List<ScreenInfo>();
        MonitorEnumProc proc = delegate (IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                list.Add(new ScreenInfo(
                    mi.szDevice,
                    new ScreenBounds(
                        mi.rcMonitor.Left,
                        mi.rcMonitor.Top,
                        mi.rcMonitor.Right - mi.rcMonitor.Left,
                        mi.rcMonitor.Bottom - mi.rcMonitor.Top),
                    (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }

            return true;
        };

        try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero); }
        finally { GC.KeepAlive(proc); }
        return list.ToArray();
    }

    /// <summary>Finds the HMONITOR whose GDI device name matches, or IntPtr.Zero.</summary>
    public static IntPtr FindHMonitor(string gdiName)
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(gdiName)) return IntPtr.Zero;

        var found = IntPtr.Zero;
        MonitorEnumProc proc = delegate (IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
        {
            if (found != IntPtr.Zero) return true; // drain the enumeration after a match

            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref mi) &&
                string.Equals(mi.szDevice, gdiName, StringComparison.OrdinalIgnoreCase))
            {
                found = hMon;
            }

            return true;
        };

        try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero); }
        finally { GC.KeepAlive(proc); }
        return found;
    }

    public readonly record struct ScreenInfo(string GdiName, ScreenBounds Bounds, bool Primary);
}
