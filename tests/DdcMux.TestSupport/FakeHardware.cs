using DdcMux.Core;

namespace DdcMux.TestSupport;

/// <summary>
/// A programmable IMonitorHardware. Every behaviour here was observed on real hardware during
/// the spikes recorded in the design spec - none is hypothetical.
/// </summary>
public sealed class FakeHardware : IMonitorHardware
{
    public sealed class Panel
    {
        public required MonitorIdentity Identity { get; init; }
        public required string GdiName { get; set; }
        public bool Primary { get; init; }
        public ScreenBounds? Bounds { get; init; }

        /// <summary>Current VCP state.</summary>
        public Dictionary<byte, uint> Values { get; } = [];

        /// <summary>Not returned by Enumerate() - models a powered-off panel.</summary>
        public bool Absent { get; set; }

        /// <summary>Number of Write calls to swallow before any takes effect. Models a monitor
        /// that misses the first write.</summary>
        public int WritesToDrop { get; set; }

        /// <summary>Never accept a write for this code. Models a panel that cannot converge.</summary>
        public HashSet<byte> CodesThatNeverTake { get; } = [];

        /// <summary>Number of subsequent Read calls to fail (Ok=false). Models the DDC blackout
        /// during a link re-sync. Decremented per read.</summary>
        public int ReadsToFail { get; set; }

        /// <summary>
        /// Arms this many failed reads after the next accepted write. Unlike ReadsToFail, this
        /// leaves the probe's required pre-write snapshot readable.
        /// </summary>
        public int ReadsToFailAfterWrite { get; set; }

        /// <summary>Values to report before settling, one per read. Models the panel reporting an
        /// input nobody wrote while it auto-scans.</summary>
        public Queue<uint> TransientReads { get; } = new();

        /// <summary>Write value that the panel accepts then reverts from, and what it reverts to.
        /// Models an input with no live source auto-returning after ~10s.</summary>
        public (byte Code, uint Target, uint RevertTo, int ReadsBeforeRevert)? AutoReturn { get; set; }

        internal int ReadsSinceAutoReturnArmed;
        internal bool AutoReturnArmed;

        /// <summary>Raw MCCS capabilities string, or null for a panel that does not answer.</summary>
        public string? Capabilities { get; set; }

        public IReadOnlyList<uint> SupportedInputs { get; init; } = [15, 17, 18];
    }

    private readonly List<Panel> _panels = [];
    private int _activeReadManyCalls;

    public int EnumerateCalls { get; private set; }
    public int ReadCalls { get; private set; }
    public int ReadManyCalls { get; private set; }
    public int ParallelReadManyCalls { get; private set; }
    public int WriteCalls { get; private set; }
    public int CapabilitiesCalls { get; private set; }

    /// <summary>Every write attempted, for asserting that retry stopped when it should.</summary>
    public List<(string GdiName, byte Code, uint Value)> WriteLog { get; } = [];
    public List<(MonitorRef Monitor, IReadOnlyList<byte> Codes)> ReadManyLog { get; } = [];

    public FakeHardware Add(Panel panel) { _panels.Add(panel); return this; }

    /// <summary>The three panels on the reference machine, on their real current inputs.</summary>
    public static FakeHardware ThreeMonitorRig() => new FakeHardware()
        .Add(new Panel
        {
            Identity = new MonitorIdentity("1002", "Q27G2G4", 268),
            GdiName = @"\\.\DISPLAY17",
            Bounds = new ScreenBounds(1640, -1080, 1920, 1080)
        }.With(VcpCode.InputSelect, 17).With(VcpCode.Brightness, 90))
        .Add(new Panel
        {
            Identity = new MonitorIdentity("1001", "Q27G2G4", 264),
            GdiName = @"\\.\DISPLAY18",
            Bounds = new ScreenBounds(3570, -1080, 1920, 1080)
        }.With(VcpCode.InputSelect, 15).With(VcpCode.Brightness, 90))
        .Add(new Panel
        {
            Identity = new MonitorIdentity("DEMO000001", "Odyssey G95NC", 256),
            GdiName = @"\\.\DISPLAY19",
            Primary = true,
            Bounds = new ScreenBounds(0, 0, 6144, 1728)
        }.With(VcpCode.InputSelect, 15).With(VcpCode.Brightness, 12));

    public Panel PanelBySerial(string serial)
        => _panels.Single(p => p.Identity.EdidSerial == serial);

    public IReadOnlyList<DiscoveredMonitor> Enumerate()
    {
        EnumerateCalls++;
        return _panels.Where(p => !p.Absent)
            .Select(p => new DiscoveredMonitor(
                p.Identity, p.GdiName, p.Identity.Model,
                $@"\\?\DISPLAY#FAKE#{p.Identity.Uid}", p.Bounds, p.Primary))
            .ToList();
    }

    public VcpReading Read(MonitorRef monitor, byte code)
    {
        ReadCalls++;
        return ReadCore(monitor, code);
    }

    private VcpReading ReadCore(MonitorRef monitor, byte code)
    {
        var panel = _panels.FirstOrDefault(p => p.GdiName == monitor.GdiName && !p.Absent);
        if (panel is null) return new VcpReading(code, false, 0, 0);

        if (panel.ReadsToFail > 0)
        {
            panel.ReadsToFail--;
            return new VcpReading(code, false, 0, 0);
        }

        if (panel.TransientReads.Count > 0)
            return new VcpReading(code, true, panel.TransientReads.Dequeue(), 100);

        if (panel.AutoReturnArmed && panel.AutoReturn is { } ar && ar.Code == code)
        {
            panel.ReadsSinceAutoReturnArmed++;
            if (panel.ReadsSinceAutoReturnArmed > ar.ReadsBeforeRevert)
            {
                panel.Values[code] = ar.RevertTo;
                panel.AutoReturnArmed = false;
            }
        }

        return panel.Values.TryGetValue(code, out var v)
            ? new VcpReading(code, true, v, 100)
            : new VcpReading(code, false, 0, 0);
    }

    public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
    {
        ReadManyCalls++;
        ReadManyLog.Add((monitor, codes.ToArray()));
        if (Interlocked.Increment(ref _activeReadManyCalls) > 1)
            ParallelReadManyCalls++;

        try
        {
            var readings = new List<VcpReading>(codes.Count);
            foreach (var code in codes)
                readings.Add(ReadCore(monitor, code));
            return readings;
        }
        finally { Interlocked.Decrement(ref _activeReadManyCalls); }
    }

    public bool Write(MonitorRef monitor, byte code, uint value)
    {
        WriteCalls++;
        WriteLog.Add((monitor.GdiName, code, value));

        var panel = _panels.FirstOrDefault(p => p.GdiName == monitor.GdiName && !p.Absent);
        if (panel is null) return false;

        if (panel.CodesThatNeverTake.Contains(code)) return true;
        if (panel.WritesToDrop > 0) { panel.WritesToDrop--; return true; }

        panel.Values[code] = value;

        if (panel.ReadsToFailAfterWrite > 0)
        {
            panel.ReadsToFail = panel.ReadsToFailAfterWrite;
            panel.ReadsToFailAfterWrite = 0;
        }

        if (panel.AutoReturn is { } ar && ar.Code == code && ar.Target == value)
        {
            panel.AutoReturnArmed = true;
            panel.ReadsSinceAutoReturnArmed = 0;
        }
        return true;
    }

    public InputCaps GetSupportedInputs(MonitorRef monitor)
    {
        var panel = _panels.FirstOrDefault(p => p.GdiName == monitor.GdiName && !p.Absent);
        return new InputCaps(VcpCode.InputSelect,
                             panel?.SupportedInputs ?? [],
                             FromCapabilitiesString: panel is not null);
    }

    public string? GetCapabilitiesString(MonitorRef monitor)
    {
        CapabilitiesCalls++;
        var panel = _panels.FirstOrDefault(p => p.GdiName == monitor.GdiName && !p.Absent);
        return panel?.Capabilities;
    }
}

internal static class PanelExtensions
{
    public static FakeHardware.Panel With(this FakeHardware.Panel panel, byte code, uint value)
    {
        panel.Values[code] = value;
        return panel;
    }
}
