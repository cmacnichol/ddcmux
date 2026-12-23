using System.Diagnostics;

namespace DdcMux.Core;

/// <summary>
/// Serialises DDC/CI access across processes.
///
/// A rapid double-press launches two ddcmux.exe processes that both start writing to the same I2C
/// bus. DDC is flaky enough on an idle bus - Open() failed ~1 in 60 before retries were added -
/// that concurrent access risks lost or corrupted writes. A system-wide named mutex is released
/// automatically if a process dies, so there is nothing to clean up after a crash.
/// The acquired handle must be disposed on the thread that acquired it.
/// </summary>
public sealed class HardwareLock : IDisposable
{
    /// <summary>Global\ rather than Local\ so a second signed-in session cannot race the first.</summary>
    public const string MutexName = @"Global\ddcmux-ddc-access";

    private static readonly TimeSpan OpenRetryInterval = TimeSpan.FromMilliseconds(50);

    private Mutex? _mutex;
    private bool _held;
    private readonly int _owningThreadId;

    private HardwareLock(Mutex mutex, bool held)
    {
        _mutex = mutex;
        _held = held;
        _owningThreadId = Environment.CurrentManagedThreadId;
    }

    public static bool TryAcquire(TimeSpan timeout, out HardwareLock? handle) =>
        TryAcquire(MutexName, timeout, out handle);

    internal static bool TryAcquire(string mutexName, TimeSpan timeout, out HardwareLock? handle)
    {
        handle = null;
        var waited = Stopwatch.StartNew();

        Mutex mutex;
        while (true)
        {
            try
            {
                mutex = new Mutex(initiallyOwned: false, mutexName);
                break;
            }
            catch (UnauthorizedAccessException)
            {
                // Another user's or an elevated ddcmux created the mutex, and its default security does
                // not let this process open it. It exists only while that ddcmux is running, so this
                // is contention: retry until it goes away or the caller's timeout expires.
                var left = timeout - waited.Elapsed;
                if (left <= TimeSpan.Zero) return false;
                Thread.Sleep(left < OpenRetryInterval ? left : OpenRetryInterval);
            }
        }

        bool held;
        try
        {
            var remaining = timeout - waited.Elapsed;
            held = mutex.WaitOne(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // A previous holder died without releasing. We now own it, and the hardware is idle.
            held = true;
        }

        if (!held)
        {
            mutex.Dispose();
            return false;
        }

        handle = new HardwareLock(mutex, held);
        return true;
    }

    public void Dispose()
    {
        if (_mutex is null)
        {
            return;
        }

        if (_held)
        {
            if (Environment.CurrentManagedThreadId != _owningThreadId)
            {
                throw new InvalidOperationException(
                    "HardwareLock must be disposed on the thread that acquired it.");
            }

            _mutex.ReleaseMutex();
            _held = false;
        }

        _mutex.Dispose();
        _mutex = null;
    }
}
