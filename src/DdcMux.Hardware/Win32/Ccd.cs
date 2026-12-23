using System.Runtime.InteropServices;

namespace DdcMux.Hardware.Win32;

/// <summary>Windows CCD topology and monitor identity interop.</summary>
public static partial class Ccd
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DEVICE_INFO_GET_TARGET_NAME = 2;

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
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths,
        ref uint numModes, [Out] MODE_INFO_PAD[] modes, IntPtr current);

    // LibraryImport does not support the required ByValTStr fields. DllImport remains AOT-safe,
    // with a generated runtime stub, and preserves the measured CCD layout exactly.
    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TARGET_DEVICE_NAME request);

    /// <summary>One active display path: stable identity plus the current GDI name.</summary>
    public readonly record struct MonitorPath(string GdiName, string Friendly, string DevicePath, string Hwid, uint Uid);

    /// <summary>
    /// Enumerates every active display path, pairing the volatile GDI name with the stable
    /// hardware id and port UID parsed out of the monitor device path.
    /// </summary>
    public static MonitorPath[] EnumeratePaths()
    {
        if (!OperatingSystem.IsWindows()) return [];

        var result = new List<MonitorPath>();
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var numPaths, out var numModes) != 0)
            return result.ToArray();

        var paths = new PATH_INFO[numPaths];
        var modes = new MODE_INFO_PAD[numModes];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != 0)
            return result.ToArray();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < numPaths; i++)
        {
            var src = new SOURCE_DEVICE_NAME();
            src.header.type = DEVICE_INFO_GET_SOURCE_NAME;
            src.header.size = (uint)Marshal.SizeOf<SOURCE_DEVICE_NAME>();
            src.header.adapterId = paths[i].sourceInfo.adapterId;
            src.header.id = paths[i].sourceInfo.id;
            if (DisplayConfigGetDeviceInfo(ref src) != 0) continue;

            var tgt = new TARGET_DEVICE_NAME();
            tgt.header.type = DEVICE_INFO_GET_TARGET_NAME;
            tgt.header.size = (uint)Marshal.SizeOf<TARGET_DEVICE_NAME>();
            tgt.header.adapterId = paths[i].targetInfo.adapterId;
            tgt.header.id = paths[i].targetInfo.id;
            if (DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;

            // A target can be reachable through more than one path. Empty names cannot be resolved
            // to an HMONITOR, so skip both cases before exposing a monitor path.
            if (string.IsNullOrWhiteSpace(src.viewGdiDeviceName)) continue;
            if (!seen.Add(src.viewGdiDeviceName)) continue;

            result.Add(new MonitorPath(
                src.viewGdiDeviceName,
                tgt.monitorFriendlyDeviceName,
                tgt.monitorDevicePath,
                ParseHwid(tgt.monitorDevicePath),
                ParseUid(tgt.monitorDevicePath)));
        }

        return result.ToArray();
    }

    // \\?\DISPLAY#AOC2702#7&1a2b3c4d&0&UID268#{guid} -> AOC2702
    private static string ParseHwid(string devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return string.Empty;
        var parts = devicePath.Split('#');
        return parts.Length > 1 ? parts[1] : string.Empty;
    }

    // ...&UID268#... -> 268
    private static uint ParseUid(string devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return 0;
        var at = devicePath.IndexOf("UID", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return 0;

        var i = at + 3;
        uint value = 0;
        var any = false;
        while (i < devicePath.Length && devicePath[i] is >= '0' and <= '9')
        {
            value = value * 10 + (uint)(devicePath[i] - '0');
            any = true;
            i++;
        }

        return any ? value : 0;
    }
}
