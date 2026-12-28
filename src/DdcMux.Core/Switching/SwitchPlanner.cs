namespace DdcMux.Core;

/// <summary>
/// Turns a source label into the writes needed to select it everywhere it exists.
///
/// Planning deliberately performs no hardware reads: writing VCP 60 the value it already holds is
/// a no-op for the panel, so nothing needs reading to decide what to write. Skipping unchanged
/// values is the executor's concern, and only in reconcile mode.
/// </summary>
public sealed class SwitchPlanner(MonitorResolver resolver, DdcMuxConfig config)
{
    public SwitchPlan PlanSource(string sourceLabel)
    {
        var declared = config.Sources.FirstOrDefault(
            s => string.Equals(s, sourceLabel, StringComparison.OrdinalIgnoreCase));

        if (declared is null)
        {
            var known = config.Sources.Count > 0
                ? string.Join(", ", config.Sources.Select(s => $"'{s}'"))
                : "none configured";
            throw new SwitchPlanException(
                $"Unknown source '{sourceLabel}'. Known sources: {known}. " +
                "Run 'ddcmux setup' to define sources.");
        }

        if (config.Monitors.Count == 0)
            throw new SwitchPlanException(
                "No monitors are configured. Run 'ddcmux setup' to add monitors.");

        var live = resolver.Snapshot();
        var writes = new List<PlannedWrite>();
        var skipped = new List<string>();
        var absent = new List<string>();
        var collisions = new List<PlannedCollision>();
        var ambiguous = new List<PlannedAmbiguity>();

        // serial+code -> first alias that claimed it, to catch aliases collapsing onto one panel.
        var claimed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var monitor in config.Monitors)
        {
            var target = monitor.InputForLabel(declared);
            if (target is null) { skipped.Add(monitor.Alias); continue; }

            var matches = MonitorResolver.WithSerial(live, monitor.EdidSerial);
            if (matches.Count == 0) { absent.Add(monitor.Alias); continue; }
            if (matches.Count > 1)
            {
                ambiguous.Add(new PlannedAmbiguity(
                    monitor.Alias,
                    VcpCode.InputSelect,
                    target.Value,
                    $"Not written. {MonitorResolver.DescribeAmbiguity(matches)}"));
                continue;
            }

            var found = matches[0];

            var key = $"{found.Identity.EdidSerial}|{VcpCode.Format(VcpCode.InputSelect)}";
            if (claimed.TryGetValue(key, out var owner))
            {
                var detail =
                    $"Aliases '{owner}' and '{monitor.Alias}' both resolve to " +
                    $"{found.Describe()} for VCP {VcpCode.Format(VcpCode.InputSelect)}. " +
                    $"'{monitor.Alias}' was not written because '{owner}' claimed this panel first; " +
                    "run 'ddcmux doctor'.";
                collisions.Add(new PlannedCollision(
                    monitor.Alias,
                    owner,
                    VcpCode.InputSelect,
                    target.Value,
                    detail));
                continue;
            }
            claimed[key] = monitor.Alias;

            writes.Add(new PlannedWrite(
                monitor.Alias, found.Identity, found.GdiName,
                VcpCode.InputSelect, target.Value, CurrentValue: null));
        }

        return new SwitchPlan(declared, writes, skipped, absent, collisions) { Ambiguous = ambiguous };
    }

    /// <summary>
    /// Which source the current readings correspond to, or null when they match none.
    /// Monitors absent from the readings are ignored so a powered-off panel does not mask
    /// an otherwise unambiguous state.
    /// </summary>
    public string? ActiveSource(IReadOnlyDictionary<string, uint> readingsBySerial)
    {
        foreach (var source in config.Sources)
        {
            bool anyChecked = false;
            bool allMatch = true;

            foreach (var monitor in config.Monitors)
            {
                var expected = monitor.InputForLabel(source);
                if (expected is null) continue;
                if (!readingsBySerial.TryGetValue(monitor.EdidSerial, out var actual)) continue;

                anyChecked = true;
                if (actual != expected.Value) { allMatch = false; break; }
            }

            if (anyChecked && allMatch) return source;
        }
        return null;
    }

    /// <summary>
    /// Advances through the configured source order. An unknown or unreadable active source starts
    /// from the first configured source so repeated default invocations remain predictable.
    ///
    /// Sources that cannot change a connected monitor are skipped. Selecting one would leave every
    /// input as it was, so the next press would select it again and never get past it.
    /// </summary>
    public string NextSource(string? active)
    {
        if (config.Sources.Count == 0)
            throw new SwitchPlanException(
                "No sources are configured. Run 'ddcmux setup' to define sources.");

        var index = config.Sources.FindIndex(
            source => string.Equals(source, active, StringComparison.OrdinalIgnoreCase));

        var order = Enumerable.Range(1, config.Sources.Count)
            .Select(step => config.Sources[(index + step) % config.Sources.Count])
            .ToArray();

        // With nothing connected, still name a mapped source so the caller reports the missing
        // monitors rather than a configuration problem.
        return order.FirstOrDefault(IsOnAConnectedMonitor)
               ?? order.FirstOrDefault(source => MonitorsWith(source).Any())
               ?? throw new SwitchPlanException(
                   "No source is on any monitor input. Run 'ddcmux setup' to choose an input for " +
                   "each source.");
    }

    private bool IsOnAConnectedMonitor(string source) =>
        MonitorsWith(source).Any(monitor =>
            MonitorResolver.WithSerial(resolver.Snapshot(), monitor.EdidSerial).Count > 0);

    private IEnumerable<MonitorConfig> MonitorsWith(string source) =>
        config.Monitors.Where(monitor => monitor.InputForLabel(source) is not null);
}
