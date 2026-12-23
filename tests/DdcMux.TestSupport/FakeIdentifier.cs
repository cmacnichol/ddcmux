using DdcMux.Core.Setup;

namespace DdcMux.TestSupport;

/// <summary>Records which monitors were identified, in order, and whether each handle was released.</summary>
public sealed class FakeIdentifier(
    IdentificationMethod method = IdentificationMethod.Overlay,
    string? detail = null) : IMonitorIdentifier
{
    private readonly List<string> _identified = [];

    public IReadOnlyList<string> Identified => _identified;

    /// <summary>Handles created but not yet disposed. The wizard must never leave one open.</summary>
    public int Active { get; private set; }

    public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
    {
        _identified.Add(monitor.GdiName);
        Active++;
        return new Handle(this, method, detail);
    }

    private sealed class Handle(
        FakeIdentifier owner,
        IdentificationMethod method,
        string? detail) : IDisposable, IIdentificationStatus, IIdentificationDetails
    {
        private bool _disposed;

        public bool IsActive => !_disposed && method != IdentificationMethod.Unavailable;
        public IdentificationMethod Method => method;
        public string? Detail => detail;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner.Active--;
        }
    }
}
