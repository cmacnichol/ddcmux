namespace DdcMux.Core;

public sealed class MonitorResolutionException(string message) : Exception(message);

/// <summary>
/// Resolves a user-supplied token to a live monitor, or throws.
///
/// It throws deliberately. NirSoft's executable substituted the first enumerated monitor for any
/// unrecognised monitor string and returned success, so every stale alias silently read and wrote
/// the wrong panel. Guessing is worse than failing here.
/// </summary>
public sealed class MonitorResolver(
    IMonitorHardware hardware,
    DdcMuxConfig config,
    IReadOnlyList<DiscoveredMonitor>? snapshot = null)
{
    private IReadOnlyList<DiscoveredMonitor>? _snapshot = snapshot;

    /// <summary>Enumerates once and reuses the result for this resolver's lifetime. Enumeration
    /// costs ~15ms, so it is not repeated per lookup - but a resolver must not outlive an
    /// operation that could change the topology.</summary>
    public IReadOnlyList<DiscoveredMonitor> Snapshot() => _snapshot ??= hardware.Enumerate();

    public bool TryResolve(string token, out DiscoveredMonitor monitor)
    {
        try { monitor = Resolve(token); return true; }
        catch (MonitorResolutionException) { monitor = null!; return false; }
    }

    public DiscoveredMonitor Resolve(string token)
    {
        var live = Snapshot();
        if (live.Count == 0)
            throw new MonitorResolutionException(
                "No active monitors detected. Check that displays are powered on and connected.");

        if (string.IsNullOrWhiteSpace(token))
            throw new MonitorResolutionException("No monitor was specified.");

        token = token.Trim();

        // 1. Configured alias -> EDID serial.
        var configured = config.FindByAlias(token);
        if (configured is not null)
        {
            var bySerial = WithSerial(live, configured.EdidSerial);
            if (bySerial.Count == 1) return bySerial[0];
            if (bySerial.Count > 1)
                throw new MonitorResolutionException(
                    $"Monitor alias '{token}' is ambiguous. {DescribeAmbiguity(bySerial)}");

            throw new MonitorResolutionException(
                $"Monitor alias '{token}' points at EDID serial '{configured.EdidSerial}', which is " +
                $"not currently connected. Connected: {DescribeLive(live)}.");
        }

        // 2. EDID serial given directly.
        var serialMatches = WithSerial(live, token);
        if (serialMatches.Count == 1) return serialMatches[0];
        if (serialMatches.Count > 1)
            throw new MonitorResolutionException(
                $"Monitor '{token}' is ambiguous. {DescribeAmbiguity(serialMatches)}");

        // 3. Live GDI device name, tolerating only an exact trailing \Monitor0.
        var bare = token;
        const string monitorZeroSuffix = @"\Monitor0";
        if (token.EndsWith(monitorZeroSuffix, StringComparison.OrdinalIgnoreCase))
            bare = token[..^monitorZeroSuffix.Length];

        var gdiMatch = live.FirstOrDefault(m =>
            string.Equals(m.GdiName, bare, StringComparison.OrdinalIgnoreCase));
        if (gdiMatch is not null) return gdiMatch;

        // 4. Model name, only when it identifies exactly one panel.
        var modelMatches = live.Where(m =>
            string.Equals(m.Identity.Model, token, StringComparison.OrdinalIgnoreCase)).ToList();

        if (modelMatches.Count == 1) return modelMatches[0];
        if (modelMatches.Count > 1)
            throw new MonitorResolutionException(
                $"Model '{token}' matches {modelMatches.Count} connected monitors " +
                $"(serials: {string.Join(", ", modelMatches.Select(m => m.Identity.EdidSerial))}). " +
                "Use an alias or an EDID serial instead.");

        var aliases = config.Monitors.Count > 0
            ? "aliases: " + string.Join(", ", config.Monitors.Select(m => $"'{m.Alias}'")) + "; "
            : "no aliases configured; ";

        throw new MonitorResolutionException(
            $"Could not resolve monitor '{token}'. Known {aliases}connected: {DescribeLive(live)}.");
    }

    /// <summary>
    /// Every live monitor reporting this serial. More than one means the serial does not identify
    /// a panel: some models ship without a serial, or with the same one on every unit.
    /// </summary>
    internal static IReadOnlyList<DiscoveredMonitor> WithSerial(
        IReadOnlyList<DiscoveredMonitor> live,
        string serial)
        => live.Where(m =>
            !string.IsNullOrEmpty(m.Identity.EdidSerial) &&
            string.Equals(m.Identity.EdidSerial, serial, StringComparison.OrdinalIgnoreCase)).ToList();

    internal static string DescribeAmbiguity(IReadOnlyList<DiscoveredMonitor> matches)
        => $"{matches.Count} connected monitors report " +
           (string.IsNullOrEmpty(matches[0].Identity.EdidSerial)
               ? "no EDID serial on the same port"
               : $"EDID serial '{matches[0].Identity.EdidSerial}'") +
           $": {DescribeLive(matches)}. " +
           "ddcmux will not guess between them.";

    private static string DescribeLive(IReadOnlyList<DiscoveredMonitor> live)
        => string.Join("; ", live.Select(m => m.Describe()));
}
