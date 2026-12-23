using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace DdcMux.Core.Setup;

public enum ProbeVerdict
{
    /// <summary>The panel switched and stayed. Something is plugged into that input.</summary>
    Live,

    /// <summary>The panel took the value and then auto-returned: the input carries no signal.</summary>
    NoLiveSource,

    /// <summary>The panel never reported the value, or could not be read at all.</summary>
    Unreachable,

    /// <summary>Probed successfully but the revert did not read back. The user must check.</summary>
    RevertFailed
}

public sealed record ProbeResult(uint Value, ProbeVerdict Verdict, uint? Observed, string Detail);

/// <summary>
/// Switches one monitor to one input, holds it so the user can look, and puts it back.
///
/// A panel switched to an input with no live source may auto-scan and restore its previous input
/// unaided. The probe observes that auto-return as the answer, then avoids fighting the firmware.
/// The single-monitor signature prevents a probe from hiding the wizard on every display.
/// </summary>
public sealed class InputProbe(IMonitorHardware hardware)
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    public ProbeResult Probe(
        SetupMonitor monitor,
        uint inputValue,
        TimeSpan hold,
        Action<TimeSpan>? onTick = null)
    {
        if (!monitor.Inputs.Contains(inputValue))
        {
            throw new SetupException(
                $"Input {inputValue} is not one this monitor reported " +
                $"({string.Join(", ", monitor.Inputs)}).");
        }

        // The setup model can be minutes old. Only a fresh hardware value is safe to restore.
        if (!TryRead(monitor.Identity, out var original))
        {
            return new ProbeResult(inputValue, ProbeVerdict.Unreachable, null,
                "The monitor could not be resolved uniquely or did not answer, so there is " +
                "nothing to put it back to. Not probed.");
        }

        if (!original.Ok)
        {
            return new ProbeResult(inputValue, ProbeVerdict.Unreachable, null,
                "The monitor did not answer, so there is nothing to put it back to. Not probed.");
        }

        if (original.Current == inputValue)
        {
            return new ProbeResult(inputValue, ProbeVerdict.Live, inputValue,
                "The monitor is already showing this input.");
        }

        var targetAttempted = false;
        var targetAccepted = false;
        var observed = false;
        var autoReturned = false;
        ExceptionDispatchInfo? exerciseFailure = null;

        // A false return or exception does not prove the panel stayed unchanged. Some hardware
        // mutates before the transport reports failure, so the write attempt itself is inside the
        // restoration boundary.
        try
        {
            if (!FreshMonitorLocator.TryResolve(hardware, monitor.Identity, out var target))
            {
                return new ProbeResult(inputValue, ProbeVerdict.Unreachable, null,
                    "The monitor is no longer connected uniquely. Not probed.");
            }

            targetAttempted = true;
            targetAccepted = hardware.Write(target, VcpCode.InputSelect, inputValue);
            if (targetAccepted)
            {
                observed = PollForTarget(monitor.Identity, inputValue);
                if (observed)
                    autoReturned = HoldAndWatch(monitor.Identity, inputValue, hold, onTick);
            }
        }
        catch (Exception exception)
        {
            exerciseFailure = ExceptionDispatchInfo.Capture(exception);
        }

        var restoration = targetAttempted
            ? Revert(monitor.Identity, original.Current)
            : (Confirmed: true, Failure: (Exception?)null);
        if (exerciseFailure is not null)
        {
            if (!restoration.Confirmed)
            {
                exerciseFailure.SourceException.Data["InputProbeRestorationFailure"] =
                    restoration.Failure ?? RestorationFailure(original.Current);
            }

            exerciseFailure.Throw();
        }

        if (!restoration.Confirmed)
        {
            return new ProbeResult(inputValue, ProbeVerdict.RevertFailed,
                observed ? inputValue : null,
                $"Could not confirm the monitor returned to input {original.Current}. Check it " +
                "before continuing.");
        }

        if (!targetAccepted)
        {
            return new ProbeResult(inputValue, ProbeVerdict.Unreachable, null,
                "The monitor refused the write.");
        }

        if (autoReturned)
        {
            return new ProbeResult(inputValue, ProbeVerdict.NoLiveSource, inputValue,
                "The monitor accepted this input, found no signal, and left it before the " +
                "countdown ended. Nothing appears to be plugged into it.");
        }

        if (!observed)
        {
            return new ProbeResult(inputValue, ProbeVerdict.Unreachable, null,
                "The monitor never reported this input. It may not be wired to anything, or the " +
                "panel may not support switching to it.");
        }

        return new ProbeResult(inputValue, ProbeVerdict.Live, inputValue,
            "The monitor switched to this input and back.");
    }

    /// <summary>
    /// A failed read is a DDC blackout, not a mismatch. A third value is panel scan noise, so both
    /// cases continue polling until the input-select settle budget expires.
    /// </summary>
    private bool PollForTarget(MonitorIdentity identity, uint target)
    {
        var window = SettleProfile.For(VcpCode.InputSelect);
        var clock = Stopwatch.StartNew();

        do
        {
            if (!TryRead(identity, out var reading))
                return false;

            if (reading.Ok && reading.Current == target)
                return true;
        }
        while (clock.ElapsedMilliseconds < window.PollBudgetMs);

        return false;
    }

    private (bool Confirmed, Exception? Failure) Revert(MonitorIdentity identity, uint original)
    {
        var failures = new List<Exception>();

        // A dead input often auto-returns unaided. Confirm before writing so the probe does not
        // fight firmware that has already recovered.
        try
        {
            if (TryRead(identity, out var current) && current.Ok && current.Current == original)
                return (true, null);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        // Otherwise attempt exactly one explicit restore write, then confirm by polling.
        try
        {
            if (!FreshMonitorLocator.TryResolve(hardware, identity, out var monitor))
            {
                failures.Add(new InvalidOperationException(
                    "The monitor could not be resolved uniquely for the restore write."));
            }
            else if (!hardware.Write(monitor, VcpCode.InputSelect, original))
            {
                failures.Add(new InvalidOperationException(
                    $"The monitor did not acknowledge the restore write to input {original}."));
            }
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        try
        {
            if (PollForTarget(identity, original))
                return (true, null);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        return (false, RestorationFailure(original, failures));
    }

    private static Exception RestorationFailure(
        uint original,
        IReadOnlyCollection<Exception>? failures = null)
    {
        var message = $"Could not confirm restoration to input {original}.";
        if (failures is null || failures.Count == 0)
            return new InvalidOperationException(message);

        return new InvalidOperationException(message, new AggregateException(failures));
    }

    private bool HoldAndWatch(
        MonitorIdentity identity,
        uint target,
        TimeSpan hold,
        Action<TimeSpan>? onTick)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            if (!TryRead(identity, out var reading))
                return false;

            if (reading.Ok && reading.Current != target)
            {
                // The target was already observed. Returning to the original or entering a third
                // scanning value is the measured dead-input auto-scan sequence.
                return true;
            }

            var remaining = hold - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;

            onTick?.Invoke(remaining);
            Thread.Sleep(remaining < TickInterval ? remaining : TickInterval);
        }
        while (clock.Elapsed < hold);

        onTick?.Invoke(TimeSpan.Zero);
        return false;
    }

    private bool TryRead(MonitorIdentity identity, out VcpReading reading)
    {
        if (!FreshMonitorLocator.TryResolve(hardware, identity, out var monitor))
        {
            reading = default;
            return false;
        }

        reading = hardware.Read(monitor, VcpCode.InputSelect);
        return true;
    }
}
