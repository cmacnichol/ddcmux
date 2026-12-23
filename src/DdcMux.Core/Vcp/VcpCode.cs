using System.Globalization;

namespace DdcMux.Core;

/// <summary>
/// VCP codes are hexadecimal by MCCS convention: "60" is 0x60 (input select), "10" is 0x10
/// (brightness), "D6" is power mode. Feature *values* are decimal by contrast (15 = DP1,
/// 17 = HDMI1, 18 = HDMI2) and are never parsed here.
/// </summary>
public static class VcpCode
{
    public const byte InputSelect = 0x60;
    public const byte Brightness = 0x10;

    public static byte Parse(string text)
        => TryParse(text, out var code)
            ? code
            : throw new FormatException(
                $"VCP code '{text}' is not valid. Expected one or two hexadecimal digits with no " +
                "prefix, for example '60' (input select), '10' (brightness) or 'D6' (power mode).");

    public static bool TryParse(string? text, out byte code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var trimmed = text.Trim();
        if (trimmed.Length is 0 or > 2) return false;

        foreach (var c in trimmed)
        {
            bool isHexDigit = c is >= '0' and <= '9'
                                or >= 'a' and <= 'f'
                                or >= 'A' and <= 'F';
            if (!isHexDigit) return false;
        }

        return byte.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
    }

    public static string Format(byte code)
        => code.ToString("X2", CultureInfo.InvariantCulture);
}
