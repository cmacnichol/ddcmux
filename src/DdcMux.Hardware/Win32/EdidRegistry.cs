using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace DdcMux.Hardware.Win32;

public readonly record struct EdidInfo(string Serial, string Model, string Manufacturer);

/// <summary>
/// Reads EDID identity from the registry rather than WMI, because System.Management is not
/// AOT-friendly. Serials are byte-identical to WMI's.
///
/// Lookups use the full device instance, never the port UID alone. Windows keeps the entries of
/// monitors that are no longer connected, and a UID names a port rather than a panel, so a UID match
/// can return the identity of whatever was plugged into that port before.
///
/// The serial rule must match WMI's SerialNumberID exactly or migrated aliases stop matching
/// live hardware: descriptor-0xFF string when non-empty, otherwise the numeric serial from
/// EDID bytes 12-15 as decimal. Both cases occur on real panels: the AOC Q27G2G4 has no serial
/// descriptor and yields a short number, while the Samsung Odyssey G95NC yields a descriptor string.
/// </summary>
public static class EdidRegistry
{
    private const string DisplayEnumKey = @"SYSTEM\CurrentControlSet\Enum\DISPLAY";

    /// <summary>
    /// EDID identity of the monitor behind one live device path, or null when Windows holds none.
    /// </summary>
    public static EdidInfo? Find(string? devicePath) => Find(devicePath, ReadEdid);

    /// <param name="readEdid">Maps a hardware id and device instance to raw EDID bytes.</param>
    internal static EdidInfo? Find(string? devicePath, Func<string, string, byte[]?> readEdid)
    {
        if (!TryParseDevicePath(devicePath, out var hwid, out var instance)) return null;

        var edid = readEdid(hwid, instance);
        var serial = ExtractSerial(edid);
        return serial.Length == 0 ? null : new EdidInfo(serial, ExtractModel(edid), hwid);
    }

    private static byte[]? ReadEdid(string hwid, string instance)
    {
        if (!OperatingSystem.IsWindows()) return null;

        using var parameters = Registry.LocalMachine.OpenSubKey(
            $@"{DisplayEnumKey}\{hwid}\{instance}\Device Parameters");
        return parameters?.GetValue("EDID") as byte[];
    }

    /// <summary>\\?\DISPLAY#AOC2702#7&amp;1a2b3c4d&amp;0&amp;UID268#{guid} -> AOC2702, 7&amp;1a2b3c4d&amp;0&amp;UID268.</summary>
    private static bool TryParseDevicePath(string? devicePath, out string hwid, out string instance)
    {
        hwid = instance = "";
        var parts = devicePath?.Split('#') ?? [];
        if (parts.Length < 3 ||
            !parts[0].EndsWith("DISPLAY", StringComparison.OrdinalIgnoreCase) ||
            parts[1].Length == 0 ||
            parts[2].Length == 0) return false;

        hwid = parts[1];
        instance = parts[2];
        return true;
    }

    public static string ExtractSerial(byte[]? edid)
    {
        if (edid is null || edid.Length < 128) return "";

        var descriptor = ExtractDescriptorString(edid, tag: 0xFF);
        if (!string.IsNullOrWhiteSpace(descriptor)) return descriptor.Trim();

        var numeric = (uint)edid[12]
                    | ((uint)edid[13] << 8)
                    | ((uint)edid[14] << 16)
                    | ((uint)edid[15] << 24);

        return numeric.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Monitor name from the 0xFC descriptor, empty when absent.</summary>
    public static string ExtractModel(byte[]? edid)
        => edid is null || edid.Length < 128 ? "" : ExtractDescriptorString(edid, tag: 0xFC).Trim();

    /// <summary>
    /// EDID base block holds four 18-byte descriptors at 54, 72, 90 and 108. A descriptor carries
    /// a string when bytes 0-2 are zero and byte 3 is the tag; ASCII lives in bytes 5-17,
    /// terminated by 0x0A and padded with spaces.
    /// </summary>
    private static string ExtractDescriptorString(byte[] edid, byte tag)
    {
        foreach (var offset in stackalloc[] { 54, 72, 90, 108 })
        {
            if (offset + 18 > edid.Length) continue;
            if (edid[offset] != 0x00 || edid[offset + 1] != 0x00 ||
                edid[offset + 2] != 0x00 || edid[offset + 3] != tag) continue;

            var text = new StringBuilder(13);
            for (var i = offset + 5; i < offset + 18; i++)
            {
                if (edid[i] == 0x0A) break;
                text.Append((char)edid[i]);
            }

            return text.ToString();
        }

        return "";
    }
}
