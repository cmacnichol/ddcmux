namespace DdcMux.Core;

/// <summary>Stable monitor identity. EdidSerial is the identity; Uid is informational.</summary>
public readonly record struct MonitorIdentity(string EdidSerial, string Model, uint Uid);

public readonly record struct ScreenBounds(int Left, int Top, int Width, int Height)
{
    public override string ToString() => $"{Left},{Top} {Width}x{Height}";
}

/// <summary>
/// Addresses a monitor for a hardware operation. Holds the GDI device name, which is volatile -
/// always obtained from a fresh Enumerate(), never persisted.
/// </summary>
public readonly record struct MonitorRef(string GdiName);

/// <summary>
/// Result of one VCP read. Ok=false means the panel did not answer, which is NOT the same as
/// reading a wrong value: during an input switch a panel stops answering for ~800ms and then
/// flickers for ~3.8s. Callers must treat Ok=false as "poll again", never as a mismatch.
/// </summary>
public readonly record struct VcpReading(byte Code, bool Ok, uint Current, uint Maximum);

public sealed record DiscoveredMonitor(
    MonitorIdentity Identity,
    string GdiName,
    string Friendly,
    string DevicePath,
    ScreenBounds? Bounds,
    bool Primary)
{
    public MonitorRef Ref => new(GdiName);
    public string Describe() => $"{Identity.Model} [serial {Identity.EdidSerial}] on {GdiName}";
}

/// <summary>Values a panel reports as valid for a code. FromCapabilitiesString is false when the
/// list was inferred from the maximum value or fell back to the standard MCCS set.</summary>
public sealed record InputCaps(byte Code, IReadOnlyList<uint> SupportedValues, bool FromCapabilitiesString);
