using System.Security.Cryptography;
using System.Text;

namespace DdcMux.Core;

/// <summary>
/// Cross-process lock for one config path. This is deliberately separate from HardwareLock:
/// config-file coordination must never hold the DDC/CI mutex or extend its same-thread lifetime.
/// </summary>
internal sealed class ConfigFileLock : IDisposable
{
    private readonly int _owningThreadId;
    private Mutex? _mutex;
    private bool _held;

    private ConfigFileLock(Mutex mutex)
    {
        _mutex = mutex;
        _held = true;
        _owningThreadId = Environment.CurrentManagedThreadId;
    }

    public static ConfigFileLock Acquire(string targetPath, TimeSpan timeout)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, MutexNameFor(targetPath));
        }
        catch (Exception ex)
        {
            throw new ConfigException(
                $"Could not create the config lock for '{targetPath}': {ex.Message}",
                ex);
        }

        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                // The prior process died while using this config. We now own the mutex.
                acquired = true;
            }

            if (!acquired)
            {
                throw new ConfigException(
                    $"Timed out waiting to access configuration at '{targetPath}'.");
            }

            return new ConfigFileLock(mutex);
        }
        catch
        {
            if (!acquired)
                mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_mutex is null)
            return;

        if (_held)
        {
            if (Environment.CurrentManagedThreadId != _owningThreadId)
            {
                throw new InvalidOperationException(
                    "ConfigFileLock must be disposed on the thread that acquired it.");
            }

            _mutex.ReleaseMutex();
            _held = false;
        }

        _mutex.Dispose();
        _mutex = null;
    }

    private static string MutexNameFor(string targetPath)
    {
        var canonicalPath = Path.GetFullPath(targetPath);
        if (OperatingSystem.IsWindows())
            canonicalPath = canonicalPath.ToUpperInvariant();

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath));
        return $@"Global\ddcmux-config-migration-{Convert.ToHexString(hash)}";
    }
}
