namespace DdcMux.Core;

/// <summary>Executes generic VCP writes against monitor identities resolved from live hardware.</summary>
public sealed class VcpExecutor(IMonitorHardware hardware)
{
    /// <summary>
    /// Measured cost of one DDC operation. Poll counts therefore model elapsed settle budgets
    /// without injecting a clock or adding sleeps between inherently slow DDC reads.
    /// </summary>
    private const int DdcOperationMs = 61;

    public VcpOperationReport Execute(VcpWritePlan plan, VcpExecutionOptions options)
        => ExecuteCore(plan, options, compatibility: null);

    internal VcpOperationReport Execute(
        VcpWritePlan plan,
        VcpExecutionOptions options,
        VcpExecutionCompatibility compatibility)
        => ExecuteCore(plan, options, compatibility);

    private VcpOperationReport ExecuteCore(
        VcpWritePlan plan,
        VcpExecutionOptions options,
        VcpExecutionCompatibility? compatibility)
    {
        var orderedResults = new VcpOperationResult?[plan.Writes.Count];
        var ready = ResolveAndPreflight(plan.Writes, options, orderedResults, compatibility);
        var verification = WriteSequentially(ready, options, orderedResults, compatibility);

        if (verification.Count > 0)
        {
            VerifyAndRetry(verification, options.RetryCount, compatibility);
            foreach (var state in verification)
                orderedResults[state.Resolved.Index] = Classify(state);
        }

        var results = new List<VcpOperationResult>(
            plan.PreflightResults.Count + orderedResults.Length);
        results.AddRange(plan.PreflightResults);
        results.AddRange(orderedResults.Select(result => result!));
        return new VcpOperationReport(plan.Operation, results);
    }

    private List<ResolvedWrite> ResolveAndPreflight(
        IReadOnlyList<PlannedVcpWrite> writes,
        VcpExecutionOptions options,
        VcpOperationResult?[] results,
        VcpExecutionCompatibility? compatibility)
    {
        if (writes.Count == 0) return [];

        var live = compatibility?.UsePlannedMonitorReferences == true
            ? PlannedMonitors(writes)
            : hardware.Enumerate();
        var claims = new HashSet<(string Serial, byte Code)>(SerialCodeComparer.Instance);
        var ready = new List<ResolvedWrite>(writes.Count);

        for (var index = 0; index < writes.Count; index++)
        {
            var write = writes[index];

            if (compatibility?.TrustPlanClaims != true &&
                !claims.Add((write.Identity.EdidSerial, write.Code)))
            {
                results[index] = Result(write, VcpOperationOutcome.Collision,
                    $"Another requested target already claimed serial " +
                    $"'{write.Identity.EdidSerial}' and VCP code {VcpCode.Format(write.Code)}; " +
                    "the first claim wins.");
                continue;
            }

            var monitor = Find(live, write.Identity, out var ambiguity);
            if (ambiguity is not null)
            {
                results[index] = Result(write, VcpOperationOutcome.Failed,
                    $"No write was attempted. {ambiguity}");
                continue;
            }

            if (monitor is null)
            {
                results[index] = Result(write, VcpOperationOutcome.Absent,
                    "Monitor is not connected or is powered off.");
                continue;
            }

            SettleWindow? settle = null;
            if (write.Verification == VerificationPolicy.Managed && options.Verify)
            {
                settle = compatibility?.StaticSettle switch
                {
                    StaticSettleCompatibility.InputSelectOnly
                        when write.Code == VcpCode.InputSelect => write.StaticSettle,
                    StaticSettleCompatibility.AnyCode => write.StaticSettle,
                    _ => null
                };
                if (settle is null && !SettleProfile.TryFor(write.Code, out settle))
                {
                    results[index] = Result(write, VcpOperationOutcome.Failed,
                        $"Managed verification for VCP code {VcpCode.Format(write.Code)} has no " +
                        "approved settle policy; no write was attempted.");
                    continue;
                }
            }

            var before = write.CurrentValue;
            uint? maximum = null;
            if (options.SkipUnchanged && write.Verification == VerificationPolicy.Managed)
            {
                var reading = hardware.Read(monitor.Ref, write.Code);
                if (reading.Ok)
                {
                    before = reading.Current;
                    maximum = reading.Maximum;
                    if (reading.Current == write.Target)
                    {
                        results[index] = Result(
                            write,
                            VcpOperationOutcome.AlreadyCorrect,
                            null,
                            before,
                            maximum,
                            new VcpExecutionDiagnostics(
                                VcpExecutionSignal.None,
                                reading.Current,
                                SuccessfulReads: 1));
                        continue;
                    }
                }
            }

            ready.Add(new ResolvedWrite(index, write, monitor.Ref, settle, before, maximum));
        }

        return ready;
    }

    private List<VerificationState> WriteSequentially(
        IReadOnlyList<ResolvedWrite> writes,
        VcpExecutionOptions options,
        VcpOperationResult?[] results,
        VcpExecutionCompatibility? compatibility)
    {
        var verification = new List<VerificationState>();

        foreach (var resolved in OrderWrites(writes, compatibility))
        {
            var write = resolved.Write;
            var acknowledged = hardware.Write(resolved.Monitor, write.Code, write.Target);
            var preserveVerifiedWrite =
                compatibility?.IgnoreRejectedVerifiedWrites == true &&
                options.Verify &&
                write.Verification == VerificationPolicy.Managed;
            if (!acknowledged && !preserveVerifiedWrite)
            {
                results[resolved.Index] = Result(write, VcpOperationOutcome.Failed,
                    $"The monitor rejected the write for VCP code {VcpCode.Format(write.Code)}.",
                    resolved.Before,
                    resolved.Maximum,
                    new VcpExecutionDiagnostics(
                        VcpExecutionSignal.WriteRejected,
                        LastObserved: null,
                        SuccessfulReads: 0));
                continue;
            }

            if (write.Verification == VerificationPolicy.AcknowledgementOnly)
            {
                results[resolved.Index] = Result(
                    write,
                    VcpOperationOutcome.AcknowledgedUnverifiable,
                    "The monitor acknowledged the write; this operation is intentionally unverifiable.",
                    resolved.Before,
                    resolved.Maximum);
                continue;
            }

            if (!options.Verify)
            {
                results[resolved.Index] = Result(
                    write,
                    VcpOperationOutcome.Applied,
                    "not verified",
                    resolved.Before,
                    resolved.Maximum);
                continue;
            }

            verification.Add(new VerificationState(resolved));
        }

        if (compatibility?.GroupWritesByMonitor == true)
            verification.Sort((left, right) =>
                left.Resolved.Index.CompareTo(right.Resolved.Index));

        return verification;
    }

    private void VerifyAndRetry(
        List<VerificationState> tracked,
        int retryCount,
        VcpExecutionCompatibility? compatibility)
    {
        RefreshMonitors(tracked);
        PollBudget(tracked);
        ConfirmObservedTargets(tracked);

        for (var attempt = 0; attempt < Math.Max(0, retryCount); attempt++)
        {
            var retryable = tracked.Where(IsRetryable).ToList();
            if (retryable.Count == 0) break;

            foreach (var state in OrderRetries(retryable, compatibility))
            {
                state.RetryAttempts++;
                var acknowledged = hardware.Write(
                        state.Resolved.Monitor,
                        state.Resolved.Write.Code,
                        state.Resolved.Write.Target);
                if (!acknowledged && compatibility?.IgnoreRejectedVerifiedWrites != true)
                {
                    state.Rejected = true;
                    state.RejectionDetail =
                        $"The monitor rejected retry {state.RetryAttempts} for VCP code " +
                        $"{VcpCode.Format(state.Resolved.Write.Code)}.";
                }
            }

            var accepted = retryable.Where(state => !state.Rejected).ToList();
            if (accepted.Count == 0) continue;

            RefreshMonitors(accepted);
            PollBudget(accepted);
            ConfirmObservedTargets(accepted);
        }
    }

    private void RefreshMonitors(IReadOnlyList<VerificationState> tracked)
    {
        if (tracked.Count == 0) return;

        var live = hardware.Enumerate();
        foreach (var state in tracked)
        {
            var monitor = Find(live, state.Resolved.Write.Identity, out var ambiguity);
            if (ambiguity is not null)
            {
                state.Ambiguity = ambiguity;
                continue;
            }

            if (monitor is null)
            {
                state.Vanished = true;
                continue;
            }

            state.Rebind(monitor.Ref);
        }
    }

    private void PollBudget(IReadOnlyList<VerificationState> tracked)
    {
        while (true)
        {
            var outstanding = tracked.Where(state =>
                !state.Satisfied &&
                !state.RevertedAfterTarget &&
                !state.Vanished &&
                !state.Rejected &&
                state.Ambiguity is null &&
                state.Polls < state.MaxPolls).ToList();

            if (outstanding.Count == 0) return;
            foreach (var state in outstanding) PollOnce(state);
        }
    }

    private void ConfirmObservedTargets(IReadOnlyList<VerificationState> tracked)
    {
        foreach (var state in tracked.Where(state => state.Satisfied)) PollOnce(state);
    }

    private void PollOnce(VerificationState state)
    {
        state.Polls++;
        var reading = hardware.Read(
            state.Resolved.Monitor,
            state.Resolved.Write.Code);

        if (!reading.Ok) return;

        state.LastRead = reading.Current;
        state.Maximum = reading.Maximum;
        state.SuccessfulReads++;

        if (reading.Current == state.Resolved.Write.Target)
            state.SawTarget = true;
        else if (state.SawTarget)
            state.RevertedAfterTarget = true;
    }

    private static bool IsRetryable(VerificationState state)
        => !state.Satisfied &&
           !state.RevertedAfterTarget &&
           !state.Vanished &&
           !state.Rejected &&
           state.Ambiguity is null &&
           state.Polls >= state.MaxPolls;

    private static VcpOperationResult Classify(VerificationState state)
    {
        var resolved = state.Resolved;
        var write = resolved.Write;

        if (state.Satisfied)
            return Result(
                write,
                state.RetryAttempts > 0
                    ? VcpOperationOutcome.Recovered
                    : VcpOperationOutcome.Applied,
                state.RetryAttempts > 0
                    ? $"Verified after {state.RetryAttempts} retry attempt(s)."
                    : null,
                resolved.Before,
                state.Maximum ?? resolved.Maximum,
                new VcpExecutionDiagnostics(
                    VcpExecutionSignal.None,
                    state.LastRead,
                    state.SuccessfulReads));

        if (state.RevertedAfterTarget)
            return Result(
                write,
                VcpOperationOutcome.Failed,
                $"The panel reported target {write.Target}, then reverted to " +
                $"{state.LastRead?.ToString() ?? "another value"}; not retried because the " +
                "verified target did not remain applied.",
                resolved.Before,
                state.Maximum ?? resolved.Maximum,
                new VcpExecutionDiagnostics(
                    VcpExecutionSignal.ObservedThenReverted,
                    state.LastRead,
                    state.SuccessfulReads));

        if (state.Rejected)
            return Result(
                write,
                VcpOperationOutcome.Failed,
                state.RejectionDetail,
                resolved.Before,
                state.Maximum ?? resolved.Maximum,
                new VcpExecutionDiagnostics(
                    VcpExecutionSignal.WriteRejected,
                    state.LastRead,
                    state.SuccessfulReads));

        if (state.Ambiguity is not null)
            return Result(
                write,
                VcpOperationOutcome.Failed,
                $"The write was sent but could not be verified. {state.Ambiguity}",
                resolved.Before,
                state.Maximum ?? resolved.Maximum);

        if (state.Vanished)
            return Result(
                write,
                VcpOperationOutcome.Absent,
                "Monitor stopped responding during verification; it may have powered off.",
                resolved.Before,
                state.Maximum ?? resolved.Maximum,
                new VcpExecutionDiagnostics(
                    VcpExecutionSignal.Vanished,
                    state.LastRead,
                    state.SuccessfulReads));

        var detail = state.SuccessfulReads == 0
            ? $"Verification timed out after {state.Window.PollBudgetMs}ms " +
              $"({state.MaxPolls} polls); the monitor never answered a read."
            : $"Verification timed out after {state.Window.PollBudgetMs}ms " +
              $"({state.MaxPolls} polls); wrote {write.Target} but the monitor still reports " +
              $"{state.LastRead}.";

        return Result(
            write,
            VcpOperationOutcome.Failed,
            detail,
            resolved.Before,
            state.Maximum ?? resolved.Maximum,
            new VcpExecutionDiagnostics(
                VcpExecutionSignal.TimedOut,
                state.LastRead,
                state.SuccessfulReads));
    }

    /// <summary>
    /// Finds the panel for a planned identity. When several panels report the same serial, the port
    /// UID captured moments earlier in this same operation tells them apart; if it cannot, the
    /// target is ambiguous and is never guessed. A panel with no readable EDID has no serial, so
    /// only that port UID can identify it; it is reachable here through an explicit GDI name.
    /// </summary>
    private static DiscoveredMonitor? Find(
        IReadOnlyList<DiscoveredMonitor> monitors,
        MonitorIdentity identity,
        out string? ambiguity)
    {
        ambiguity = null;
        var hasSerial = !string.IsNullOrEmpty(identity.EdidSerial);
        var matches = hasSerial
            ? MonitorResolver.WithSerial(monitors, identity.EdidSerial)
            : monitors.Where(monitor => string.IsNullOrEmpty(monitor.Identity.EdidSerial)).ToList();
        if (hasSerial && matches.Count <= 1) return matches.FirstOrDefault();

        var samePort = matches.Where(monitor => monitor.Identity.Uid == identity.Uid).ToList();
        if (samePort.Count == 1) return samePort[0];
        if (!hasSerial && samePort.Count == 0) return null;

        ambiguity = MonitorResolver.DescribeAmbiguity(hasSerial ? matches : samePort);
        return null;
    }

    private static IReadOnlyList<DiscoveredMonitor> PlannedMonitors(
        IReadOnlyList<PlannedVcpWrite> writes)
        => writes
            .GroupBy(write => write.Identity.EdidSerial, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var write = group.First();
                return new DiscoveredMonitor(
                    write.Identity,
                    write.GdiName,
                    write.Identity.Model,
                    DevicePath: string.Empty,
                    Bounds: null,
                    Primary: false);
            })
            .ToList();

    private static IEnumerable<ResolvedWrite> OrderWrites(
        IReadOnlyList<ResolvedWrite> writes,
        VcpExecutionCompatibility? compatibility)
        => compatibility?.GroupWritesByMonitor == true
            ? writes.GroupBy(
                    write => write.Monitor.GdiName,
                    StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => group)
            : writes;

    private static IEnumerable<VerificationState> OrderRetries(
        IReadOnlyList<VerificationState> states,
        VcpExecutionCompatibility? compatibility)
        => compatibility?.GroupWritesByMonitor == true
            ? states.GroupBy(
                    state => state.Resolved.Monitor.GdiName,
                    StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => group)
            : states;

    private static VcpOperationResult Result(
        PlannedVcpWrite write,
        VcpOperationOutcome outcome,
        string? detail,
        uint? before = null,
        uint? maximum = null,
        VcpExecutionDiagnostics? diagnostics = null)
        => new VcpOperationResult(
            write.Alias,
            write.Identity.EdidSerial,
            write.Setting,
            write.Code,
            before ?? write.CurrentValue,
            write.Target,
            maximum,
            outcome,
            detail)
        {
            Diagnostics = diagnostics ?? VcpExecutionDiagnostics.None
        };

    private sealed record ResolvedWrite(
        int Index,
        PlannedVcpWrite Write,
        MonitorRef Monitor,
        SettleWindow? Settle,
        uint? Before,
        uint? Maximum);

    private sealed class VerificationState(ResolvedWrite resolved)
    {
        public ResolvedWrite Resolved { get; private set; } = resolved;
        public SettleWindow Window { get; } = resolved.Settle!;
        public int MaxPolls { get; } = Math.Max(2, resolved.Settle!.PollBudgetMs / DdcOperationMs);
        public int Polls { get; set; }
        public int SuccessfulReads { get; set; }
        public int RetryAttempts { get; set; }
        public uint? LastRead { get; set; }
        public uint? Maximum { get; set; }
        public bool SawTarget { get; set; }
        public bool RevertedAfterTarget { get; set; }
        public bool Vanished { get; set; }
        public bool Rejected { get; set; }
        public string? RejectionDetail { get; set; }
        public string? Ambiguity { get; set; }
        public bool Satisfied => SawTarget && !RevertedAfterTarget;

        public void Rebind(MonitorRef monitor)
        {
            Resolved = Resolved with { Monitor = monitor };
            Polls = 0;
            Vanished = false;
        }
    }

    private sealed class SerialCodeComparer : IEqualityComparer<(string Serial, byte Code)>
    {
        public static SerialCodeComparer Instance { get; } = new();

        public bool Equals((string Serial, byte Code) left, (string Serial, byte Code) right)
            => left.Code == right.Code &&
               string.Equals(left.Serial, right.Serial, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Serial, byte Code) value)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.Serial), value.Code);
    }
}
