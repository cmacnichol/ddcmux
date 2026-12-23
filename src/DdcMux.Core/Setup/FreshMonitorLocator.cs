namespace DdcMux.Core.Setup;

/// <summary>
/// Resolves setup's durable EDID identity immediately before a hardware operation. GDI names are
/// topology-local addresses and can be reassigned after a link or display-topology change.
/// </summary>
public static class FreshMonitorLocator
{
    public static bool TryResolve(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        out MonitorRef reference)
    {
        reference = default;
        if (!TryResolveMonitor(hardware, identity, out var monitor))
            return false;

        reference = monitor.Ref;
        return true;
    }

    public static bool TryResolveMonitor(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        out DiscoveredMonitor monitor)
    {
        monitor = null!;
        if (string.IsNullOrWhiteSpace(identity.EdidSerial))
            return false;

        var matches = hardware.Enumerate()
            .Where(monitor => string.Equals(
                monitor.Identity.EdidSerial,
                identity.EdidSerial,
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();

        if (matches.Count != 1)
            return false;

        monitor = matches[0];
        return true;
    }
}
