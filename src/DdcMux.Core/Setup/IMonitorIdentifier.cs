namespace DdcMux.Core.Setup;

/// <summary>
/// Shows the user which physical panel the wizard is asking about. Identification lasts as long as
/// the returned handle is undisposed, so the wizard holds one per monitor step.
///
/// Implementations must never write VCP 0x60: switching a panel's input to identify it would take
/// the wizard off the user's screen.
/// </summary>
public interface IMonitorIdentifier
{
    IDisposable Identify(SetupMonitor monitor, int ordinal, int total);
}

/// <summary>
/// Optional status exposed by an identification handle. Handles without this contract are treated
/// as inactive so the wizard never claims a marker it cannot prove is visible.
/// </summary>
public interface IIdentificationStatus
{
    bool IsActive { get; }
}

/// <summary>How an identification handle marked the requested monitor.</summary>
public enum IdentificationMethod
{
    Overlay,
    BrightnessFallback,
    Unavailable
}

/// <summary>
/// Optional method details exposed by an identification handle. Consumers that need to report
/// identification outcomes can distinguish the overlay, the recoverable brightness fallback, and
/// an unavailable marker without changing the lifetime contract of <see cref="IMonitorIdentifier"/>.
/// </summary>
public interface IIdentificationDetails
{
    IdentificationMethod Method { get; }
    string? Detail { get; }
}

/// <summary>Identification unavailable or suppressed. Does nothing, safely.</summary>
public sealed class NullIdentifier : IMonitorIdentifier
{
    public static NullIdentifier Instance { get; } = new();

    private NullIdentifier() { }

    public IDisposable Identify(SetupMonitor monitor, int ordinal, int total) => new NoOp();

    private sealed class NoOp : IDisposable, IIdentificationStatus
    {
        public bool IsActive => false;

        public void Dispose() { }
    }
}
