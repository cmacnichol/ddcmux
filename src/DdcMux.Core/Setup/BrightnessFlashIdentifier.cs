using System.Runtime.ExceptionServices;

namespace DdcMux.Core.Setup;

/// <summary>
/// Brightness may not be back to what it was. This is its own type so that setup can tell the user
/// and carry on, without also hiding unrelated failures.
/// </summary>
public sealed class BrightnessRestoreException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Identifies a monitor by dimming or brightening it, and restores the original on dispose.
///
/// This is the fallback for a panel with no Windows desktop bounds, where no overlay window can be
/// placed (spec section 8). It is also the whole identification story on a machine where the Win32
/// overlay cannot be created.
///
/// Brightness (VCP 0x10) only. It normally reads back on the first attempt, but bounded target and
/// restoration polls verify both directions. Unlike input select, it cannot strand a display.
/// </summary>
public sealed class BrightnessFlashIdentifier(IMonitorHardware hardware) : IMonitorIdentifier
{
    /// <summary>How far to move brightness. Large enough to be unmistakable across the room.</summary>
    private const uint Delta = 40;
    private const int DdcOperationMilliseconds = 61;

    public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
    {
        if (!FreshMonitorLocator.TryResolve(hardware, monitor.Identity, out var reference))
            return NullIdentifier.Instance.Identify(monitor, ordinal, total);

        var reading = hardware.Read(reference, VcpCode.Brightness);

        // With no known original there is nothing to restore to, so do not write at all.
        if (!reading.Ok) return NullIdentifier.Instance.Identify(monitor, ordinal, total);

        if (!TrySelectSafeTarget(reading, out var flashed))
        {
            return NullIdentifier.Instance.Identify(monitor, ordinal, total);
        }

        ExceptionDispatchInfo? writeFailure = null;
        var accepted = false;
        try
        {
            if (!FreshMonitorLocator.TryResolve(hardware, monitor.Identity, out reference))
                return NullIdentifier.Instance.Identify(monitor, ordinal, total);

            accepted = hardware.Write(reference, VcpCode.Brightness, flashed);
        }
        catch (Exception exception)
        {
            writeFailure = ExceptionDispatchInfo.Capture(exception);
        }

        if (!accepted)
        {
            var restoration = Restore(
                hardware,
                monitor.Identity,
                reading.Current,
                requireWriteAcknowledgement: false);
            if (writeFailure is not null)
            {
                if (!restoration.Confirmed)
                    writeFailure.SourceException.Data["BrightnessFlashRestorationFailure"] =
                        restoration.Failure;
                writeFailure.Throw();
            }

            if (!restoration.Confirmed)
                throw restoration.Failure!;

            return NullIdentifier.Instance.Identify(monitor, ordinal, total);
        }

        ExceptionDispatchInfo? verificationFailure = null;
        var verified = false;
        try
        {
            verified = PollFor(hardware, monitor.Identity, flashed);
        }
        catch (Exception exception)
        {
            verificationFailure = ExceptionDispatchInfo.Capture(exception);
        }

        if (!verified)
        {
            var restoration = Restore(
                hardware,
                monitor.Identity,
                reading.Current,
                requireWriteAcknowledgement: true);
            if (verificationFailure is not null)
            {
                if (!restoration.Confirmed)
                    verificationFailure.SourceException.Data["BrightnessFlashRestorationFailure"] =
                        restoration.Failure;
                verificationFailure.Throw();
            }

            if (!restoration.Confirmed)
                throw restoration.Failure!;

            return NullIdentifier.Instance.Identify(monitor, ordinal, total);
        }

        return new Flash(hardware, monitor.Identity, reading.Current);
    }

    /// <summary>
    /// Selects the same safe, distinct, nonzero target used by <see cref="Identify"/>.
    /// Hardware availability gates call this before permitting the real brightness exercise.
    /// </summary>
    public static bool TrySelectSafeTarget(VcpReading reading, out uint target)
    {
        target = default;
        if (!reading.Ok || reading.Current == 0)
            return false;

        var maximum = reading.Maximum == 0 ? 100u : reading.Maximum;
        if (reading.Current > maximum ||
            !TrySelectTarget(reading.Current, maximum, out var selected))
        {
            return false;
        }

        target = selected;
        return true;
    }

    private static bool TrySelectTarget(uint current, uint maximum, out uint target)
    {
        if (current > maximum / 2)
        {
            target = current > Delta ? current - Delta : current > 1 ? 1 : current;
        }
        else
        {
            target = Math.Min(current + Delta, maximum);
        }

        // Zero brightness can black out a panel. If it is the only distinct value (1/1), do not
        // identify through DDC at all.
        return target != current && target != 0;
    }

    private static (bool Confirmed, Exception? Failure) Restore(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        uint original,
        bool requireWriteAcknowledgement)
    {
        var failures = new List<Exception>();

        try
        {
            if (!requireWriteAcknowledgement &&
                TryRead(hardware, identity, out var current) &&
                current.Ok &&
                current.Current == original)
            {
                return (true, null);
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        var acknowledged = false;
        try
        {
            if (!FreshMonitorLocator.TryResolve(hardware, identity, out var monitor))
            {
                failures.Add(new InvalidOperationException(
                    "The monitor could not be resolved uniquely for brightness restoration."));
            }
            else
            {
                acknowledged = hardware.Write(monitor, VcpCode.Brightness, original);
                if (!acknowledged)
                {
                    failures.Add(new InvalidOperationException(
                        $"The monitor did not acknowledge restoring brightness to {original}."));
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        var readBack = false;
        try
        {
            for (var poll = 0; poll < MaxPolls; poll++)
            {
                if (!TryRead(hardware, identity, out var reading))
                    break;

                if (reading.Ok && reading.Current == original)
                {
                    readBack = true;
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        if (acknowledged && readBack)
            return (true, null);

        return (
            false,
            new BrightnessRestoreException(
                $"Could not confirm that {identity.Model} (serial {identity.EdidSerial}) was restored " +
                $"to brightness {original}. Check it, and use its own buttons to set it if needed.",
                failures.Count == 0 ? null : new AggregateException(failures)));
    }

    private static bool TryRead(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        out VcpReading reading)
    {
        if (!FreshMonitorLocator.TryResolve(hardware, identity, out var monitor))
        {
            reading = default;
            return false;
        }

        reading = hardware.Read(monitor, VcpCode.Brightness);
        return true;
    }

    private static bool PollFor(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        uint expected)
    {
        for (var poll = 0; poll < MaxPolls; poll++)
        {
            if (!TryRead(hardware, identity, out var reading))
                return false;

            if (reading.Ok && reading.Current == expected)
                return true;
        }

        return false;
    }

    private static int MaxPolls => Math.Max(
        2,
        SettleProfile.For(VcpCode.Brightness).PollBudgetMs / DdcOperationMilliseconds);

    private sealed class Flash(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        uint original) : IDisposable, IIdentificationStatus
    {
        private bool _restored;

        public bool IsActive => !_restored;

        public void Dispose()
        {
            if (_restored) return;

            var restoration = Restore(
                hardware,
                identity,
                original,
                requireWriteAcknowledgement: true);
            if (!restoration.Confirmed)
                throw restoration.Failure!;

            _restored = true;
        }
    }
}
