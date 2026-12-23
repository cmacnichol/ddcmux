using System.Runtime.InteropServices;
using System.Text;

namespace DdcMux.Hardware.Win32;

/// <summary>
/// The MCCS capabilities request. Two calls: ask for the length, then ask for the string.
///
/// The reply is ASCII (LPSTR), not Unicode. Marshalling it as UTF-16 produces garbage, which is
/// why the buffer here is a byte[] decoded explicitly rather than a StringBuilder.
///
/// This is SLOW - the panel enumerates its own feature set and several seconds per monitor is
/// normal. Only 'ddcmux setup' calls it, once per monitor.
/// </summary>
public static class DdcCapabilities
{
    /// <summary>A sane ceiling. Real strings run 200-800 bytes; anything past this is a bad reply.</summary>
    private const uint MaxLength = 64 * 1024;

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint length);

    [DllImport("dxva2.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CapabilitiesRequestAndCapabilitiesReply(
        IntPtr hMonitor,
        [Out] byte[] buffer,
        uint length);

    public static bool TryGet(IntPtr handle, out string capabilities)
    {
        capabilities = "";
        if (handle == IntPtr.Zero) return false;

        if (!GetCapabilitiesStringLength(handle, out var length)) return false;
        if (length is 0 or > MaxLength) return false;

        var buffer = new byte[length];
        if (!CapabilitiesRequestAndCapabilitiesReply(handle, buffer, length)) return false;

        // The length includes the terminating NUL; some panels pad beyond it.
        var end = Array.IndexOf(buffer, (byte)0);
        if (end < 0) end = buffer.Length;
        if (end == 0) return false;

        capabilities = Encoding.ASCII.GetString(buffer, 0, end);
        return !string.IsNullOrWhiteSpace(capabilities);
    }
}
