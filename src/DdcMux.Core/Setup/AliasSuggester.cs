namespace DdcMux.Core.Setup;

/// <summary>
/// Orders monitors the way they sit on the desk and proposes a name for each. Positional names are
/// what make the wizard fast: the user presses Enter three times rather than inventing labels.
///
/// Nothing here is identity - a suggestion is a default the user overwrites. Identity is the EDID
/// serial, always.
/// </summary>
public static class AliasSuggester
{
    /// <summary>Two panels are in the same row if they overlap vertically by at least this much of
    /// the shorter one. Panels of different heights sit side by side with different tops.</summary>
    private const double RowOverlapFraction = 0.5;

    /// <summary>Left to right, top to bottom. Monitors with no desktop bounds sort last.</summary>
    public static IReadOnlyList<DiscoveredMonitor> DesktopOrder(IReadOnlyList<DiscoveredMonitor> monitors)
    {
        var placed = monitors.Where(m => m.Bounds is not null).ToList();

        var ordered = new List<DiscoveredMonitor>(monitors.Count);
        foreach (var row in Rows(placed))
            ordered.AddRange(row.OrderBy(m => m.Bounds!.Value.Left));

        ordered.AddRange(monitors.Where(m => m.Bounds is null));
        return ordered;
    }

    /// <summary>One suggestion per monitor, positionally aligned with the input list.</summary>
    public static IReadOnlyList<string> Suggest(IReadOnlyList<DiscoveredMonitor> inDesktopOrder)
    {
        if (inDesktopOrder.Count == 0) return [];

        var rows = Rows(inDesktopOrder.Where(m => m.Bounds is not null).ToList());
        var positional = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var r = 0; r < rows.Count; r++)
        {
            var vertical = rows.Count == 1 ? "" : r == 0 ? "Top" : r == rows.Count - 1 ? "Bottom" : "Middle";
            var inRow = rows[r].OrderBy(m => m.Bounds!.Value.Left).ToList();

            for (var c = 0; c < inRow.Count; c++)
            {
                var horizontal = inRow.Count == 1
                    ? ""
                    : c == 0 ? "Left" : c == inRow.Count - 1 ? "Right" : "Center";

                var name = vertical + horizontal;
                positional[inRow[c].GdiName] = name.Length == 0 ? "Main" : name;
            }
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(inDesktopOrder.Count);

        for (var i = 0; i < inDesktopOrder.Count; i++)
        {
            var monitor = inDesktopOrder[i];

            // The primary display is the one the user calls "main", wherever it sits.
            var proposed = inDesktopOrder.Count == 1 || monitor.Primary
                ? "Main"
                : positional.TryGetValue(monitor.GdiName, out var name) ? name : $"Monitor{i + 1}";

            var unique = proposed;
            for (var n = 2; !used.Add(unique); n++) unique = proposed + n;
            result.Add(unique);
        }

        return result;
    }

    /// <summary>Groups monitors into rows by vertical overlap, topmost row first.</summary>
    private static List<List<DiscoveredMonitor>> Rows(List<DiscoveredMonitor> placed)
    {
        var rows = new List<List<DiscoveredMonitor>>();

        foreach (var monitor in placed.OrderBy(m => m.Bounds!.Value.Top).ThenBy(m => m.Bounds!.Value.Left))
        {
            var bounds = monitor.Bounds!.Value;
            var row = rows.FirstOrDefault(existing =>
                existing.Any(other => SameRow(bounds, other.Bounds!.Value)));

            if (row is null) rows.Add([monitor]);
            else row.Add(monitor);
        }

        return rows.OrderBy(r => r.Min(m => m.Bounds!.Value.Top)).ToList();
    }

    private static bool SameRow(ScreenBounds a, ScreenBounds b)
    {
        var overlap = Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top);
        if (overlap <= 0) return false;

        return overlap >= RowOverlapFraction * Math.Min(a.Height, b.Height);
    }
}
