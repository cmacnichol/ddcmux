namespace DdcMux.Core.Setup;

public enum SelfTestOutcome
{
    /// <summary>Read, written, verified, and restored. The DDC/CI path works end to end.</summary>
    Passed,

    /// <summary>The panel never answered a read, so nothing was written to it.</summary>
    Unreadable,

    /// <summary>The panel answered reads but the test value never read back.</summary>
    WriteRejected,

    /// <summary>The test value read back but the original value did not.</summary>
    NotRestored
}

public sealed record SelfTestResult(
    string Alias,
    string Serial,
    SelfTestOutcome Outcome,
    string Detail);

public sealed record SelfTestReport(IReadOnlyList<SelfTestResult> Results)
{
    public bool AnyFailed =>
        Results.Any(result => result.Outcome != SelfTestOutcome.Passed);
}

/// <summary>
/// Proves the DDC/CI read-write-verify path using brightness (VCP 0x10) only.
///
/// Input select is deliberately never exercised because losing every display's active input
/// would make the diagnostic itself prevent recovery. Each panel's original brightness is
/// snapshotted before any write and restoration is attempted after every target-write attempt.
/// </summary>
public sealed class SelfTest(IMonitorHardware hardware)
{
    private const uint Delta = 10;

    /// <summary>
    /// Measured cost of one DDC operation. A count derived from the settle budget keeps fake
    /// tests deterministic while representing the same time window on real hardware.
    /// </summary>
    private const int DdcOperationMs = 61;

    public SelfTestReport Run(DdcMuxConfig? config = null)
    {
        var results = new List<SelfTestResult>();

        foreach (var monitor in hardware.Enumerate())
        {
            var alias = config?.FindBySerial(monitor.Identity.EdidSerial)?.Alias ?? "-";
            results.Add(Check(monitor, alias));
        }

        return new SelfTestReport(results);
    }

    private SelfTestResult Check(DiscoveredMonitor monitor, string alias)
    {
        var serial = monitor.Identity.EdidSerial;
        VcpReading original;
        try
        {
            if (!TryRead(monitor.Identity, out original))
            {
                return new SelfTestResult(
                    alias,
                    serial,
                    SelfTestOutcome.Unreadable,
                    "The panel did not answer a brightness read. DDC/CI may be disabled in its " +
                    "on-screen menu, or the cable may not carry it.");
            }
        }
        catch (Exception exception)
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.Unreadable,
                $"The panel could not be read safely: {exception.Message}");
        }

        var maximum = original.Maximum == 0 ? 100u : original.Maximum;
        if (original.Current > maximum)
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.Unreadable,
                $"The panel reported an invalid brightness of {original.Current}/{maximum}, " +
                "so no write was attempted.");
        }

        if (!TrySelectTarget(original.Current, maximum, out var target))
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.WriteRejected,
                $"Read {original.Current}/{maximum}, but no distinct brightness value could be " +
                "selected safely. No write was attempted.");
        }

        var targetVerified = false;
        var restored = false;
        Exception? operationFailure = null;
        Exception? restorationFailure = null;
        var targetAttempted = false;

        try
        {
            var targetMonitor = ResolveFresh(monitor.Identity);
            targetAttempted = true;
            targetVerified =
                hardware.Write(targetMonitor, VcpCode.Brightness, target) &&
                PollFor(monitor.Identity, target);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        if (targetAttempted)
        {
            try
            {
                var restoreMonitor = ResolveFresh(monitor.Identity);
                var acknowledged =
                    hardware.Write(restoreMonitor, VcpCode.Brightness, original.Current);
                if (!acknowledged)
                {
                    restorationFailure = new InvalidOperationException(
                        $"The panel did not acknowledge restoring brightness to " +
                        $"{original.Current}.");
                }
                else
                {
                    restored = PollFor(monitor.Identity, original.Current);
                }
            }
            catch (Exception exception)
            {
                restorationFailure = exception;
            }

            if (!restored && restorationFailure is null)
            {
                restorationFailure = new InvalidOperationException(
                    $"The original brightness {original.Current} could not be confirmed.");
            }
        }

        if (operationFailure is not null)
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.WriteRejected,
                $"Brightness exercise failed: {operationFailure.Message}." +
                RestorationDetail(
                    targetAttempted,
                    restored,
                    original.Current,
                    restorationFailure));
        }

        if (!targetVerified)
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.WriteRejected,
                $"Read {original.Current}/{maximum} but a write of {target} never read back." +
                RestorationDetail(
                    targetAttempted,
                    restored,
                    original.Current,
                    restorationFailure));
        }

        if (!restored)
        {
            return new SelfTestResult(
                alias,
                serial,
                SelfTestOutcome.NotRestored,
                $"Wrote and verified {target}, but could not confirm the return to " +
                $"{original.Current}. Check this panel's brightness." +
                ExceptionDetail(restorationFailure));
        }

        return new SelfTestResult(
            alias,
            serial,
            SelfTestOutcome.Passed,
            $"Read {original.Current}/{maximum}, wrote {target}, verified, restored.");
    }

    private static string RestorationDetail(
        bool targetAttempted,
        bool restored,
        uint original,
        Exception? failure)
    {
        if (!targetAttempted)
            return " No target write occurred, so restoration was not needed.";

        if (failure is not null)
            return " Restoration failed: " + failure.Message;

        return restored
            ? $" Original brightness {original} was confirmed restored."
            : " The original value could not be confirmed - check this panel.";
    }

    private static string ExceptionDetail(Exception? failure) =>
        failure is null ? "" : " Restoration failed: " + failure.Message;

    private bool TryRead(MonitorIdentity identity, out VcpReading reading)
    {
        for (var poll = 0; poll < MaxPolls; poll++)
        {
            reading = hardware.Read(ResolveFresh(identity), VcpCode.Brightness);
            if (reading.Ok)
                return true;
        }

        reading = default;
        return false;
    }

    private bool PollFor(MonitorIdentity identity, uint expected)
    {
        for (var poll = 0; poll < MaxPolls; poll++)
        {
            var reading = hardware.Read(ResolveFresh(identity), VcpCode.Brightness);
            if (reading.Ok && reading.Current == expected)
                return true;
        }

        return false;
    }

    private static bool TrySelectTarget(uint current, uint maximum, out uint target)
    {
        // A zero original cannot be restored without deliberately writing zero, so it is not a
        // safe self-test starting point even when a nonzero target exists.
        if (current == 0)
        {
            target = current;
            return false;
        }

        if (current >= Delta * 2)
        {
            target = current - Delta;
            return true;
        }

        // Subtraction cannot overflow because callers reject current > maximum first.
        if (maximum - current >= Delta)
        {
            target = current + Delta;
            return true;
        }

        if (current > 1)
        {
            // A smaller nonzero move avoids blacking out a low-range panel.
            target = current / 2;
            return true;
        }

        if (current == 1 && maximum > 1)
        {
            target = Math.Min(maximum, 1u + Delta);
            return true;
        }

        target = current;
        return false;
    }

    private MonitorRef ResolveFresh(MonitorIdentity identity)
    {
        if (FreshMonitorLocator.TryResolve(hardware, identity, out var monitor))
            return monitor;

        throw new InvalidOperationException(
            $"Monitor EDID serial '{identity.EdidSerial}' is missing or ambiguous in the fresh " +
            "topology.");
    }

    private static int MaxPolls =>
        Math.Max(
            2,
            SettleProfile.For(VcpCode.Brightness).PollBudgetMs / DdcOperationMs);
}
