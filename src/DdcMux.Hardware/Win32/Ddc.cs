using System.Runtime.InteropServices;

namespace DdcMux.Hardware.Win32;

/// <summary>Native DDC/CI access through Windows physical-monitor handles.</summary>
public static class Ddc
{
    internal delegate bool TryGetVcpOperation(
        IntPtr handle,
        byte code,
        out uint current,
        out uint maximum);

    private sealed record TestOperations(
        Func<string, IntPtr> Open,
        Action<IntPtr> Close,
        TryGetVcpOperation TryGetVcp);

    private sealed class TestOperationsScope(TestOperations? previous) : IDisposable
    {
        public void Dispose() => TestOperationsOverride.Value = previous;
    }

    private static readonly AsyncLocal<TestOperations?> TestOperationsOverride = new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szDescription;
    }

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        uint count,
        [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(
        IntPtr hMonitor,
        byte code,
        IntPtr pType,
        out uint current,
        out uint maximum);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitor(IntPtr hMonitor);

    /// <summary>
    /// Opens the DDC/CI handle for a GDI device name. Returns IntPtr.Zero if the monitor is not
    /// present or does not expose a physical monitor -- callers must treat Zero as a hard failure
    /// rather than falling back to another display.
    /// </summary>
    public static IntPtr Open(string gdiName)
    {
        if (TestOperationsOverride.Value is { } testOperations)
            return testOperations.Open(gdiName);

        if (string.IsNullOrWhiteSpace(gdiName)) return IntPtr.Zero;

        // Opening a physical monitor fails intermittently even on a healthy display: measured
        // ~1 in 60 without this loop, 0 in 360 with it. A silent failure means a macro does nothing.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(20);

            var hMon = MonitorEnum.FindHMonitor(gdiName);
            if (hMon == IntPtr.Zero) continue;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out var count) || count == 0) continue;

            var monitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, monitors)) continue;

            // One source maps to one panel outside clone setups; release any extras.
            for (uint i = 1; i < count; i++) DestroyPhysicalMonitor(monitors[i].hPhysicalMonitor);
            if (monitors[0].hPhysicalMonitor != IntPtr.Zero) return monitors[0].hPhysicalMonitor;
        }
        return IntPtr.Zero;
    }

    public static void Close(IntPtr handle)
    {
        if (TestOperationsOverride.Value is { } testOperations)
        {
            testOperations.Close(handle);
            return;
        }

        if (handle != IntPtr.Zero) DestroyPhysicalMonitor(handle);
    }

    public static bool TryGetVcp(IntPtr handle, byte code, out uint current, out uint maximum)
    {
        if (TestOperationsOverride.Value is { } testOperations)
            return testOperations.TryGetVcp(handle, code, out current, out maximum);

        current = 0;
        maximum = 0;
        if (handle == IntPtr.Zero) return false;

        var result = DdcReadRetry.Execute(() =>
        {
            var ok = GetVCPFeatureAndVCPFeatureReply(
                handle,
                code,
                IntPtr.Zero,
                out var value,
                out var limit);
            var error = ok ? 0 : Marshal.GetLastPInvokeError();
            return new DdcReadAttempt(ok, error, value, limit);
        });

        current = result.Ok ? result.Current : 0;
        maximum = result.Ok ? result.Maximum : 0;
        return result.Ok;
    }

    internal static IDisposable PushTestOperations(
        Func<string, IntPtr> open,
        Action<IntPtr> close,
        TryGetVcpOperation tryGetVcp)
    {
        var previous = TestOperationsOverride.Value;
        TestOperationsOverride.Value = new TestOperations(open, close, tryGetVcp);
        return new TestOperationsScope(previous);
    }

    public static bool TrySetVcp(IntPtr handle, byte code, uint value)
    {
        if (handle == IntPtr.Zero) return false;
        return SetVCPFeature(handle, code, value);
    }
}
