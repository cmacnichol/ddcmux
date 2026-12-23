namespace DdcMux.Core;

/// <summary>
/// The boundary between decisions and hardware. Everything above this interface is unit-testable;
/// the implementation below it needs real panels.
///
/// Implementations must NOT parallelise: DDC/CI serialises globally, so concurrency buys nothing
/// (measured 0.99x) while costing correctness. One operation costs ~61ms.
/// </summary>
public interface IMonitorHardware
{
    /// <summary>Active monitors, freshly enumerated. Never cached - a topology change invalidates
    /// GDI names and monitor handles alike.</summary>
    IReadOnlyList<DiscoveredMonitor> Enumerate();

    VcpReading Read(MonitorRef monitor, byte code);

    /// <summary>
    /// Reads VCP features in the supplied order. Each requested code produces one reading,
    /// including unsuccessful reads. Implementations must remain sequential because DDC/CI
    /// serialises globally.
    /// </summary>
    IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes);

    /// <summary>True when the write was acknowledged. Acknowledgement is not confirmation - the
    /// panel may still auto-return from an input with no live source.</summary>
    bool Write(MonitorRef monitor, byte code, uint value);

    InputCaps GetSupportedInputs(MonitorRef monitor);

    /// <summary>
    /// The panel's raw MCCS capabilities string, or null when it does not answer.
    ///
    /// SLOW - the panel scans itself and this can take seconds. Call it once per monitor, from
    /// 'ddcmux setup' only. No switching command may call it.
    /// </summary>
    string? GetCapabilitiesString(MonitorRef monitor);
}
