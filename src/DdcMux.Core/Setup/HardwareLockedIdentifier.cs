namespace DdcMux.Core.Setup;

/// <summary>
/// Holds the cross-process DDC lock for the complete lifetime of a standalone brightness
/// identification session. Setup must not use this wrapper because it already owns the lock.
/// </summary>
public sealed class HardwareLockedIdentifier(
    IMonitorIdentifier inner,
    TimeSpan lockTimeout) : IMonitorIdentifier
{
    public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
    {
        if (!HardwareLock.TryAcquire(lockTimeout, out var hardwareLock))
            return NullIdentifier.Instance.Identify(monitor, ordinal, total);

        try
        {
            var identification = inner.Identify(monitor, ordinal, total);
            return new LockedSession(identification, hardwareLock!, lockTimeout);
        }
        catch
        {
            hardwareLock!.Dispose();
            throw;
        }
    }

    private sealed class LockedSession(
        IDisposable inner,
        HardwareLock hardwareLock,
        TimeSpan lockTimeout) : IDisposable, IIdentificationStatus, IIdentificationDetails
    {
        private bool _disposed;
        private HardwareLock? _hardwareLock = hardwareLock;

        public bool IsActive =>
            !_disposed &&
            inner is IIdentificationStatus { IsActive: true };

        public IdentificationMethod Method =>
            (inner as IIdentificationDetails)?.Method ?? IdentificationMethod.Unavailable;

        public string? Detail => (inner as IIdentificationDetails)?.Detail;

        public void Dispose()
        {
            if (_disposed) return;

            var heldLock = _hardwareLock;
            if (heldLock is null && !HardwareLock.TryAcquire(lockTimeout, out heldLock))
            {
                throw new InvalidOperationException(
                    "Could not reacquire the hardware lock to restore monitor identification.");
            }

            try
            {
                inner.Dispose();
                _disposed = true;
            }
            finally
            {
                heldLock!.Dispose();
                _hardwareLock = null;
            }
        }
    }
}
