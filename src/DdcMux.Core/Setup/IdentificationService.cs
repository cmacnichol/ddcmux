using System.Runtime.ExceptionServices;

namespace DdcMux.Core.Setup;

/// <summary>Waits for an identification marker without coupling Core to a timer implementation.</summary>
public interface IIdentificationDelay
{
    void Wait(TimeSpan duration, CancellationToken cancellationToken);
}

/// <summary>One fully completed monitor-identification attempt.</summary>
public sealed record IdentificationResult(
    string Alias,
    string EdidSerial,
    string Model,
    IdentificationMethod Method,
    int DurationSeconds,
    string Outcome,
    string? Detail);

/// <summary>
/// Identifies connected panels one at a time. A result is produced only after its disposable
/// marker has been released, which lets a brightness fallback report a verified restoration.
/// </summary>
public sealed class IdentificationService(
    IMonitorHardware hardware,
    IMonitorIdentifier identifier,
    IIdentificationDelay delay)
{
    public IReadOnlyList<IdentificationResult> Identify(
        DdcMuxConfig? config,
        string? target,
        bool all,
        int durationSeconds,
        CancellationToken cancellationToken)
    {
        if (durationSeconds is < 1 or > 30)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationSeconds), durationSeconds, "Identification duration must be between 1 and 30 seconds.");
        }

        if (all ? !string.IsNullOrWhiteSpace(target) : string.IsNullOrWhiteSpace(target))
        {
            throw new ConfigException("Specify exactly one monitor alias or EDID serial, or use --all.");
        }

        // The enumeration is deliberately taken once and only once. It supplies the stable order
        // for --all and prevents a topology change halfway through target selection.
        var live = hardware.Enumerate();
        var selected = all ? live : [ResolveTarget(live, config, target!)];
        var results = new List<IdentificationResult>(selected.Count);

        for (var index = 0; index < selected.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var monitor = selected[index];
            var saved = config?.FindBySerial(monitor.Identity.EdidSerial);
            var alias = saved?.Alias ?? monitor.Identity.EdidSerial;
            var setupMonitor = new SetupMonitor(
                monitor.Identity,
                monitor.GdiName,
                monitor.Bounds,
                monitor.Primary,
                Inputs: [],
                CurrentInput: null);

            results.Add(IdentifyOne(
                setupMonitor,
                alias,
                durationSeconds,
                index + 1,
                selected.Count,
                cancellationToken));
        }

        return results;
    }

    private IdentificationResult IdentifyOne(
        SetupMonitor monitor,
        string alias,
        int durationSeconds,
        int ordinal,
        int total,
        CancellationToken cancellationToken)
    {
        IDisposable? session = null;
        IdentificationMethod method = IdentificationMethod.Unavailable;
        string? detail = null;
        var active = false;
        Exception? failure = null;
        ExceptionDispatchInfo? cancellation = null;

        try
        {
            session = identifier.Identify(monitor, ordinal, total);
            if (session is IIdentificationDetails identified)
            {
                method = identified.Method;
                detail = identified.Detail;
            }

            active = session is IIdentificationStatus { IsActive: true };
            if (active && method != IdentificationMethod.Unavailable)
                delay.Wait(TimeSpan.FromSeconds(durationSeconds), cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            cancellation = ExceptionDispatchInfo.Capture(exception);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            try
            {
                session?.Dispose();
            }
            catch (Exception exception)
            {
                // A failed fallback restore is an outcome, not an unreported exception. Preserve
                // cancellation, however: callers need it to stop immediately after cleanup.
                failure ??= exception;
            }
        }

        cancellation?.Throw();
        if (failure is not null)
            return Result("Failed", failure.Message);

        if (!active || method == IdentificationMethod.Unavailable)
            return Result("Failed", detail);

        return Result(method == IdentificationMethod.Overlay ? "Displayed" : "Restored", detail);

        IdentificationResult Result(string outcome, string? resultDetail) => new(
            alias,
            monitor.Identity.EdidSerial,
            monitor.Identity.Model,
            method,
            durationSeconds,
            outcome,
            resultDetail);
    }

    private static DiscoveredMonitor ResolveTarget(
        IReadOnlyList<DiscoveredMonitor> live,
        DdcMuxConfig? config,
        string target)
    {
        var token = target.Trim();
        var configured = config?.FindByAlias(token);
        if (configured is not null)
        {
            var configuredMatches = live.Where(monitor => string.Equals(
                monitor.Identity.EdidSerial,
                configured.EdidSerial,
                StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (configuredMatches.Count == 1)
                return configuredMatches[0];

            throw new MonitorResolutionException(
                $"Monitor alias '{token}' points at EDID serial '{configured.EdidSerial}', which is not currently connected.");
        }

        var matches = live.Where(monitor => string.Equals(
            monitor.Identity.EdidSerial,
            token,
            StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count == 1)
            return matches[0];

        if (matches.Count > 1)
        {
            throw new MonitorResolutionException(
                $"EDID serial '{token}' was detected more than once. Resolve the duplicate identities before identifying it.");
        }

        throw new MonitorResolutionException(
            $"Could not resolve monitor '{target}'. Identify accepts a configured alias or connected EDID serial.");
    }
}
