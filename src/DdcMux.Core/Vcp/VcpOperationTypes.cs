namespace DdcMux.Core;

public enum VerificationPolicy
{
    Managed,
    AcknowledgementOnly
}

public sealed record PlannedVcpWrite(
    string Alias,
    MonitorIdentity Identity,
    string GdiName,
    string? Setting,
    byte Code,
    uint Target,
    uint? CurrentValue,
    VerificationPolicy Verification)
{
    /// <summary>
    /// Internal compatibility metadata for a caller whose settle policy predates the safe catalog.
    /// Generic callers leave this null and continue to use the fail-closed approved lookup.
    /// </summary>
    internal SettleWindow? StaticSettle { get; init; }
}

public sealed record VcpWritePlan(
    string Operation,
    IReadOnlyList<PlannedVcpWrite> Writes,
    IReadOnlyList<VcpOperationResult> PreflightResults);

public sealed record VcpExecutionOptions(
    bool Verify = true,
    bool SkipUnchanged = false,
    int RetryCount = 1);

public enum VcpOperationOutcome
{
    AlreadyCorrect,
    Applied,
    Recovered,
    AcknowledgedUnverifiable,
    Failed,
    Absent,
    Unreadable,
    Unsupported,
    OutOfRange,
    Collision,
    Excluded
}

public sealed record VcpOperationResult(
    string Alias,
    string EdidSerial,
    string? Setting,
    byte Code,
    uint? Before,
    uint? Target,
    uint? Maximum,
    VcpOperationOutcome Outcome,
    string? Detail)
{
    /// <summary>Typed execution evidence retained for compatibility facades, never command output.</summary>
    internal VcpExecutionDiagnostics Diagnostics { get; init; } = VcpExecutionDiagnostics.None;
}

internal enum VcpExecutionSignal
{
    None,
    WriteRejected,
    ObservedThenReverted,
    Vanished,
    TimedOut
}

internal sealed record VcpExecutionDiagnostics(
    VcpExecutionSignal Signal,
    uint? LastObserved,
    int SuccessfulReads)
{
    public static VcpExecutionDiagnostics None { get; } = new(VcpExecutionSignal.None, null, 0);
}

/// <summary>
/// Opt-in execution mechanics for the Phase 1 switch facade. Public generic execution never uses
/// these allowances and retains fresh pre-write resolution, fail-closed settle lookup, and strict
/// acknowledgement handling.
/// </summary>
internal sealed record VcpExecutionCompatibility(
    bool UsePlannedMonitorReferences,
    bool TrustPlanClaims,
    bool GroupWritesByMonitor,
    bool IgnoreRejectedVerifiedWrites,
    StaticSettleCompatibility StaticSettle)
{
    public static VcpExecutionCompatibility SwitchFacade { get; } = new(
        UsePlannedMonitorReferences: true,
        TrustPlanClaims: true,
        GroupWritesByMonitor: true,
        IgnoreRejectedVerifiedWrites: true,
        StaticSettle: StaticSettleCompatibility.InputSelectOnly);

    public static VcpExecutionCompatibility LegacyRaw { get; } = new(
        UsePlannedMonitorReferences: true,
        TrustPlanClaims: true,
        GroupWritesByMonitor: true,
        IgnoreRejectedVerifiedWrites: true,
        StaticSettle: StaticSettleCompatibility.AnyCode);
}

internal enum StaticSettleCompatibility
{
    InputSelectOnly,
    AnyCode
}

public sealed record VcpOperationReport(
    string Operation,
    IReadOnlyList<VcpOperationResult> Results)
{
    public bool AnyFailed => Results.Any(result => result.Outcome is
        VcpOperationOutcome.Absent or
        VcpOperationOutcome.Unreadable or
        VcpOperationOutcome.Unsupported or
        VcpOperationOutcome.OutOfRange or
        VcpOperationOutcome.Collision or
        VcpOperationOutcome.Failed);
}
