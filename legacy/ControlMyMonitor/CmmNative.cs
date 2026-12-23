// Native DDC/CI + display-topology interop for the ControlMyMonitor PowerShell module.
//
// Why this exists: the module used to shell out to NirSoft ControlMyMonitor.exe /sjson to read
// VCP values. That scans every VCP code the monitor exposes (~27 of them at ~120ms each), so a
// single input-select read cost ~3.5s per monitor. Running several concurrently does not help --
// DDC/CI is serialised by the GPU driver. Reading one code directly through dxva2.dll costs
// ~60ms per monitor instead.
//
// It also fixes identity. \\.\DISPLAYn is a renumbering ordinal that changes whenever the display
// topology changes (which input switching itself causes), and ControlMyMonitor silently falls back
// to the first enumerated monitor when handed a name it cannot match. Here we resolve monitors by
// their EDID serial via the CCD API, and refuse to guess.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Cmm
{
    /// <summary>One active display path: stable identity plus the current GDI name.</summary>
    public struct MonitorPath
    {
        public string GdiName;      // \\.\DISPLAY17  (volatile -- resolve fresh every time)
        public string Friendly;     // "Q27G2G4"
        public string DevicePath;   // \\?\DISPLAY#AOC2702#7&1a2b3c4d&0&UID268#{guid}
        public string Hwid;         // AOC2702
        public uint   Uid;          // 268  (stable per physical port)
    }

    /// <summary>Result of reading a single VCP code.</summary>
    public struct VcpReading
    {
        public byte Code;
        public bool Ok;
        public uint Current;
        public uint Maximum;
    }

    /// <summary>
    /// Desktop geometry for one display. Sourced from GetMonitorInfo rather than
    /// System.Windows.Forms.Screen, because loading the WinForms assembly costs ~300ms and this
    /// runs on every alias resolution.
    /// </summary>
    public struct ScreenInfo
    {
        public string GdiName;
        public int Left;
        public int Top;
        public int Width;
        public int Height;
        public bool Primary;
    }

    public static class Native
    {
        // ---------------------------------------------------------------- CCD (topology + identity)

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RATIONAL { public uint Num; public uint Den; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PATH_SOURCE_INFO
        {
            public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PATH_TARGET_INFO
        {
            public LUID adapterId; public uint id; public uint modeInfoIdx;
            public uint outputTechnology; public uint rotation; public uint scaling;
            public RATIONAL refreshRate; public uint scanLineOrdering;
            public int targetAvailable; public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PATH_INFO
        {
            public PATH_SOURCE_INFO sourceInfo; public PATH_TARGET_INFO targetInfo; public uint flags;
        }

        // DISPLAYCONFIG_MODE_INFO is 64 bytes; we never read it, we just have to supply the buffer.
        [StructLayout(LayoutKind.Sequential)]
        private struct MODE_INFO_PAD { public long a, b, c, d, e, f, g, h; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVICE_INFO_HEADER
        {
            public uint type; public uint size; public LUID adapterId; public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SOURCE_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TARGET_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            public uint flags; public uint outputTechnology;
            public ushort edidManufactureId; public ushort edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]  public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        private const uint QDC_ONLY_ACTIVE_PATHS = 2;
        private const uint DEVICE_INFO_GET_SOURCE_NAME = 1;
        private const uint DEVICE_INFO_GET_TARGET_NAME = 2;

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths,
                                                     ref uint numModes, [Out] MODE_INFO_PAD[] modes, IntPtr current);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME request);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref TARGET_DEVICE_NAME request);

        /// <summary>
        /// Enumerates every active display path, pairing the volatile GDI name with the stable
        /// hardware id and port UID parsed out of the monitor device path.
        /// </summary>
        public static MonitorPath[] EnumeratePaths()
        {
            var result = new List<MonitorPath>();
            uint numPaths, numModes;

            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out numPaths, out numModes) != 0)
                return result.ToArray();

            var paths = new PATH_INFO[numPaths];
            var modes = new MODE_INFO_PAD[numModes];

            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != 0)
                return result.ToArray();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < numPaths; i++)
            {
                var src = new SOURCE_DEVICE_NAME();
                src.header.type = DEVICE_INFO_GET_SOURCE_NAME;
                src.header.size = (uint)Marshal.SizeOf(typeof(SOURCE_DEVICE_NAME));
                src.header.adapterId = paths[i].sourceInfo.adapterId;
                src.header.id = paths[i].sourceInfo.id;
                if (DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                var tgt = new TARGET_DEVICE_NAME();
                tgt.header.type = DEVICE_INFO_GET_TARGET_NAME;
                tgt.header.size = (uint)Marshal.SizeOf(typeof(TARGET_DEVICE_NAME));
                tgt.header.adapterId = paths[i].targetInfo.adapterId;
                tgt.header.id = paths[i].targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;

                // Skip paths with no usable source name, and collapse duplicates (a target can be
                // reachable through more than one path). Without this, an empty GdiName would be
                // handed to Open(), which cannot resolve it.
                if (string.IsNullOrWhiteSpace(src.viewGdiDeviceName)) continue;
                if (!seen.Add(src.viewGdiDeviceName)) continue;

                var mp = new MonitorPath();
                mp.GdiName    = src.viewGdiDeviceName;
                mp.Friendly   = tgt.monitorFriendlyDeviceName;
                mp.DevicePath = tgt.monitorDevicePath;
                mp.Hwid       = ParseHwid(tgt.monitorDevicePath);
                mp.Uid        = ParseUid(tgt.monitorDevicePath);
                result.Add(mp);
            }
            return result.ToArray();
        }

        // \\?\DISPLAY#AOC2702#7&1a2b3c4d&0&UID268#{guid}  ->  AOC2702
        private static string ParseHwid(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return "";
            var parts = devicePath.Split('#');
            return parts.Length > 1 ? parts[1] : "";
        }

        // ...&UID268#...  ->  268
        private static uint ParseUid(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return 0;
            int at = devicePath.IndexOf("UID", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            int i = at + 3;
            uint value = 0; bool any = false;
            while (i < devicePath.Length && devicePath[i] >= '0' && devicePath[i] <= '9')
            {
                value = value * 10 + (uint)(devicePath[i] - '0');
                any = true; i++;
            }
            return any ? value : 0;
        }

        // ---------------------------------------------------------------- HMONITOR

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

        private const uint MONITORINFOF_PRIMARY = 1;

        // The delegate handed to EnumDisplayMonitors must stay reachable for the duration of the
        // unmanaged call. Passing an inline lambda lets the GC collect it mid-enumeration, which
        // showed up as Open() intermittently returning IntPtr.Zero for a display that was present
        // and readable. Hold it in a local and GC.KeepAlive it past the call.

        /// <summary>Desktop geometry for every display, keyed by GDI device name.</summary>
        public static ScreenInfo[] EnumerateScreens()
        {
            var list = new List<ScreenInfo>();
            MonitorEnumProc proc = delegate (IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
            {
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (GetMonitorInfo(hMon, ref mi))
                {
                    var si = new ScreenInfo();
                    si.GdiName = mi.szDevice;
                    si.Left    = mi.rcMonitor.Left;
                    si.Top     = mi.rcMonitor.Top;
                    si.Width   = mi.rcMonitor.Right - mi.rcMonitor.Left;
                    si.Height  = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                    si.Primary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                    list.Add(si);
                }
                return true;
            };
            try { EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero); }
            finally { GC.KeepAlive(proc); }
            return list.ToArray();
        }

        /// <summary>Finds the HMONITOR whose GDI device name matches, or IntPtr.Zero.</summary>
        private static IntPtr FindHMonitor(string gdiName)
        {
            if (string.IsNullOrWhiteSpace(gdiName)) return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            MonitorEnumProc proc = delegate (IntPtr hMon, IntPtr hdc, IntPtr r, IntPtr d)
            {
                if (found != IntPtr.Zero) return true;   // already matched; drain the enumeration
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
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

        // ---------------------------------------------------------------- DDC/CI

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szDescription;
        }

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count,
                                                                  [Out] PHYSICAL_MONITOR[] monitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, IntPtr pType,
                                                                   out uint current, out uint maximum);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

        /// <summary>
        /// Opens the DDC/CI handle for a GDI device name. Returns IntPtr.Zero if the monitor is not
        /// present or does not expose a physical monitor -- callers must treat Zero as a hard failure
        /// rather than falling back to another display.
        /// </summary>
        public static IntPtr Open(string gdiName)
        {
            if (string.IsNullOrWhiteSpace(gdiName)) return IntPtr.Zero;

            // Opening a physical monitor fails intermittently (measured ~1 in 60 on a healthy
            // display) even when the panel is present and readable. A silent failure here means a
            // macro press does nothing, so retry a couple of times before giving up.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(20);

                IntPtr hMon = FindHMonitor(gdiName);
                if (hMon == IntPtr.Zero) continue;

                uint count;
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0) continue;

                var pm = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, pm)) continue;

                // One source maps to one panel in every non-cloned setup; release any extras.
                for (uint i = 1; i < count; i++) DestroyPhysicalMonitor(pm[i].hPhysicalMonitor);
                if (pm[0].hPhysicalMonitor != IntPtr.Zero) return pm[0].hPhysicalMonitor;
            }
            return IntPtr.Zero;
        }

        public static void Close(IntPtr handle)
        {
            if (handle != IntPtr.Zero) DestroyPhysicalMonitor(handle);
        }

        public static bool TryGetVcp(IntPtr handle, byte code, out uint current, out uint maximum)
        {
            current = 0; maximum = 0;
            if (handle == IntPtr.Zero) return false;
            return GetVCPFeatureAndVCPFeatureReply(handle, code, IntPtr.Zero, out current, out maximum);
        }

        public static bool TrySetVcp(IntPtr handle, byte code, uint value)
        {
            if (handle == IntPtr.Zero) return false;
            return SetVCPFeature(handle, code, value);
        }

        /// <summary>
        /// Reads several VCP codes over a single opened handle. Opening once and reusing the handle
        /// avoids paying the enumeration cost per code.
        /// </summary>
        public static VcpReading[] ReadCodes(string gdiName, byte[] codes)
        {
            var readings = new VcpReading[codes.Length];
            IntPtr h = Open(gdiName);
            try
            {
                for (int i = 0; i < codes.Length; i++)
                {
                    uint cur, max;
                    bool ok = TryGetVcp(h, codes[i], out cur, out max);
                    readings[i].Code = codes[i];
                    readings[i].Ok = ok;
                    readings[i].Current = cur;
                    readings[i].Maximum = max;
                }
            }
            finally { Close(h); }
            return readings;
        }

        /// <summary>Writes several code/value pairs over a single opened handle.</summary>
        public static bool WriteCodes(string gdiName, byte[] codes, uint[] values)
        {
            if (codes.Length != values.Length) throw new ArgumentException("codes/values length mismatch");
            IntPtr h = Open(gdiName);
            if (h == IntPtr.Zero) return false;
            try
            {
                bool all = true;
                for (int i = 0; i < codes.Length; i++)
                    if (!TrySetVcp(h, codes[i], values[i])) all = false;
                return all;
            }
            finally { Close(h); }
        }
    }
}
