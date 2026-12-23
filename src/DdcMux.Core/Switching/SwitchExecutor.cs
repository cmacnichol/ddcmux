namespace DdcMux.Core;

/// <summary>
/// Preserves the Phase 1 input-switch contract while delegating hardware execution to the generic
/// VCP executor. Compatibility metadata keeps the established trace, retry, and outcome semantics.
/// </summary>
public sealed class SwitchExecutor(IMonitorHardware hardware)
{
    public SwitchReport Execute(SwitchPlan plan, ExecuteOptions options)
        => ExecuteCore(plan, options, VcpExecutionCompatibility.SwitchFacade);

    /// <summary>Preserves arbitrary-code Phase 1 raw-set behavior without widening generic policy.</summary>
    internal SwitchReport ExecuteLegacyRaw(SwitchPlan plan, ExecuteOptions options)
        => ExecuteCore(plan, options, VcpExecutionCompatibility.LegacyRaw);

    private SwitchReport ExecuteCore(
        SwitchPlan plan,
        ExecuteOptions options,
        VcpExecutionCompatibility compatibility)
    {
        var genericPlan = new VcpWritePlan(
            Operation: "switch",
            Writes: plan.Writes.Select(write => write.ToVcpWrite(compatibility.StaticSettle)).ToList(),
            PreflightResults: LegacyPreflight(plan));
        var genericOptions = new VcpExecutionOptions(
            options.Verify,
            options.SkipUnchanged,
            options.RetryCount);
        var genericReport = new VcpExecutor(hardware).Execute(
            genericPlan,
            genericOptions,
            compatibility);

        var legacyResults = genericReport.Results
            .Select(result => ToLegacyResult(result, options))
            .ToList();

        if (options.SkipUnchanged)
            legacyResults = RestoreReconcileOrder(legacyResults, genericPlan.PreflightResults.Count);

        return new SwitchReport(legacyResults);
    }

    private static List<MonitorResult> RestoreReconcileOrder(
        IReadOnlyList<MonitorResult> results,
        int preflightCount)
    {
        var ordered = new List<MonitorResult>(results.Count);
        ordered.AddRange(results.Take(preflightCount));
        var writeResults = results.Skip(preflightCount).ToList();
        ordered.AddRange(writeResults.Where(result => result.Outcome == SwitchOutcome.AlreadyCorrect));
        ordered.AddRange(writeResults.Where(result => result.Outcome != SwitchOutcome.AlreadyCorrect));
        return ordered;
    }

    private static IReadOnlyList<VcpOperationResult> LegacyPreflight(SwitchPlan plan)
    {
        var results = new List<VcpOperationResult>(
            plan.AbsentAliases.Count + plan.SkippedNoSource.Count + plan.Collisions.Count +
            plan.Ambiguous.Count);

        foreach (var alias in plan.AbsentAliases)
            results.Add(new VcpOperationResult(
                alias,
                EdidSerial: string.Empty,
                Setting: "input-select",
                VcpCode.InputSelect,
                Before: null,
                Target: 0,
                Maximum: null,
                VcpOperationOutcome.Absent,
                "Monitor is not connected or is powered off."));

        foreach (var alias in plan.SkippedNoSource)
            results.Add(new VcpOperationResult(
                alias,
                EdidSerial: string.Empty,
                Setting: "input-select",
                VcpCode.InputSelect,
                Before: null,
                Target: 0,
                Maximum: null,
                VcpOperationOutcome.Excluded,
                $"No input on this monitor is mapped to '{plan.SourceLabel}'. Run 'ddcmux doctor'."));

        foreach (var collision in plan.Collisions)
            results.Add(new VcpOperationResult(
                collision.Alias,
                EdidSerial: string.Empty,
                Setting: collision.Code == VcpCode.InputSelect ? "input-select" : null,
                collision.Code,
                Before: null,
                collision.Target,
                Maximum: null,
                VcpOperationOutcome.Collision,
                collision.Detail));

        foreach (var ambiguity in plan.Ambiguous)
            results.Add(new VcpOperationResult(
                ambiguity.Alias,
                EdidSerial: string.Empty,
                Setting: ambiguity.Code == VcpCode.InputSelect ? "input-select" : null,
                ambiguity.Code,
                Before: null,
                ambiguity.Target,
                Maximum: null,
                VcpOperationOutcome.Failed,
                ambiguity.Detail));

        return results;
    }

    private static MonitorResult ToLegacyResult(
        VcpOperationResult result,
        ExecuteOptions options)
    {
        var target = result.Target ?? 0;
        var diagnostics = result.Diagnostics;

        if (!options.Verify && diagnostics.Signal == VcpExecutionSignal.WriteRejected)
            return new MonitorResult(
                result.Alias,
                result.Code,
                target,
                SwitchOutcome.Failed,
                LastRead: null,
                "The monitor did not acknowledge the write, so it may not have taken effect. " +
                "Run without --no-verify to confirm it and retry.");

        if (diagnostics.Signal == VcpExecutionSignal.ObservedThenReverted)
            return new MonitorResult(
                result.Alias,
                result.Code,
                target,
                SwitchOutcome.NoSourceOnTarget,
                diagnostics.LastObserved,
                $"The panel accepted input {target} then returned to " +
                $"{diagnostics.LastObserved?.ToString() ?? "another input"} on its own, which means that " +
                "input has no live source attached. Not retried - the monitor's firmware would " +
                "win. Check the cable, or relabel the input with 'ddcmux setup'.");

        if (diagnostics.Signal == VcpExecutionSignal.Vanished)
            return new MonitorResult(
                result.Alias,
                result.Code,
                target,
                SwitchOutcome.Absent,
                diagnostics.LastObserved,
                "Monitor stopped responding during the switch; it may have powered off.");

        if (diagnostics.Signal == VcpExecutionSignal.TimedOut)
            return new MonitorResult(
                result.Alias,
                result.Code,
                target,
                SwitchOutcome.Failed,
                diagnostics.LastObserved,
                diagnostics.SuccessfulReads == 0
                    ? "The monitor never answered a read, so the write could not be confirmed."
                    : $"Wrote {target} but the monitor still reports {diagnostics.LastObserved}.");

        var outcome = result.Outcome switch
        {
            VcpOperationOutcome.AlreadyCorrect => SwitchOutcome.AlreadyCorrect,
            VcpOperationOutcome.Applied => SwitchOutcome.Applied,
            VcpOperationOutcome.Recovered => SwitchOutcome.Recovered,
            VcpOperationOutcome.AcknowledgedUnverifiable => SwitchOutcome.Applied,
            VcpOperationOutcome.Absent => SwitchOutcome.Absent,
            VcpOperationOutcome.Excluded => SwitchOutcome.NotMapped,
            VcpOperationOutcome.Collision => SwitchOutcome.Collision,
            _ => SwitchOutcome.Failed
        };
        var lastRead = outcome switch
        {
            SwitchOutcome.AlreadyCorrect => diagnostics.LastObserved ?? result.Before,
            SwitchOutcome.Applied or SwitchOutcome.Recovered when options.Verify
                => diagnostics.LastObserved,
            _ => diagnostics.LastObserved
        };
        var detail = outcome switch
        {
            SwitchOutcome.Applied when !options.Verify => "not verified (--no-verify)",
            SwitchOutcome.Applied or SwitchOutcome.Recovered or SwitchOutcome.AlreadyCorrect => null,
            _ => result.Detail
        };

        return new MonitorResult(result.Alias, result.Code, target, outcome, lastRead, detail);
    }
}
