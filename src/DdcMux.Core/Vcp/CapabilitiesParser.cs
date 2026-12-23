using System.Globalization;

namespace DdcMux.Core;

/// <summary>
/// Reads an MCCS capabilities string, which a panel returns as one line of ASCII with nested
/// parentheses:
///
///   (prot(monitor)type(lcd)vcp(02 10 14(01 04) 60(0F 11 12) FF)mccs_ver(2.1))
///
/// Only the vcp(...) section matters here. Two details are easy to get wrong and are pinned by
/// tests: every number in the string is HEXADECIMAL - 60(0F 11 12) means inputs 15, 17 and 18 in
/// the decimal the rest of this codebase speaks - and a code may carry its own nested value list,
/// so 14(01 04)'s values must never be attributed to 60.
///
/// Vendors disagree about this string's exact shape, so every failure is reported as false rather
/// than thrown. Callers fall back through InputDiscovery.
/// </summary>
public static class CapabilitiesParser
{
    public static bool TryGetVcpValues(string? capabilities, byte code, out IReadOnlyList<uint> values)
    {
        values = [];
        if (string.IsNullOrWhiteSpace(capabilities)) return false;

        if (!TryExtractSection(capabilities, "vcp", out var section)) return false;

        var found = new SortedSet<uint>();
        var i = 0;
        while (i < section.Length)
        {
            if (char.IsWhiteSpace(section[i])) { i++; continue; }

            var start = i;
            while (i < section.Length && IsHexDigit(section[i])) i++;

            // A token that is not hexadecimal means this is not a shape we understand.
            if (i == start) return false;

            var token = section[start..i];
            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var listed))
                return false;

            if (i < section.Length && section[i] == '(')
            {
                if (!TryReadBalanced(section, i, out var inner, out var afterInner)) return false;
                i = afterInner;

                if (listed != code) continue;

                foreach (var value in inner.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
                        return false;
                    found.Add(parsed);
                }

                values = [.. found];
                return values.Count > 0;
            }
        }

        return false;
    }

    /// <summary>Finds name(...) at any depth and returns its balanced contents.</summary>
    private static bool TryExtractSection(string text, string name, out string section)
    {
        section = "";
        var search = 0;
        while (true)
        {
            var at = text.IndexOf(name + "(", search, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;

            // Reject a suffix match such as "asset_eep(" when looking for "eep(".
            var before = at - 1;
            if (before >= 0 && (IsHexDigit(text[before]) || char.IsLetter(text[before]) || text[before] == '_'))
            {
                search = at + 1;
                continue;
            }

            if (!TryReadBalanced(text, at + name.Length, out section, out _)) return false;
            return true;
        }
    }

    /// <summary>Reads the balanced ( ... ) beginning at open, excluding the outer parentheses.</summary>
    private static bool TryReadBalanced(string text, int open, out string inner, out int next)
    {
        inner = "";
        next = open;
        if (open >= text.Length || text[open] != '(') return false;

        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    inner = text[(open + 1)..i];
                    next = i + 1;
                    return true;
                }
            }
        }

        return false; // unbalanced: truncated reply
    }

    private static bool IsHexDigit(char c) =>
        c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
}
