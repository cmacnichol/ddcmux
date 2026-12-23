namespace DdcMux.Core;

/// <summary>Process exit codes. Launchers script against these.</summary>
public enum ExitCode
{
    Ok = 0,
    Partial = 1,      // at least one monitor reported Failed, or the desired source was not saved
    ConfigError = 2,  // bad usage, unknown source, unresolvable monitor
    NoHardware = 3    // no monitors detected at all
}

/// <summary>
/// Per-monitor result of a switch. Absent, NotMapped, Collision and NoSourceOnTarget are
/// deliberately not failures: a powered-off panel is not a fault, a source missing from a panel can
/// be intentional, a later alias colliding with an already-claimed panel is safely left unwritten,
/// and a target input with no live source is a fact about cabling. v1 logged non-failures as failures
/// and produced 766 lines of noise.
/// </summary>
public enum SwitchOutcome
{
    AlreadyCorrect,
    Applied,
    Recovered,
    NoSourceOnTarget,
    Failed,
    Absent,
    NotMapped,
    Collision
}

public sealed record PlannedWrite(
    string Alias,
    MonitorIdentity Identity,
    string GdiName,
    byte Code,
    uint Target,
    uint? CurrentValue)
{
    /// <summary>
    /// Adapts the Phase 1 plan without loading the safe-setting catalog or a settings profile.
    /// Input selection carries its static VCP 60 identity; raw Phase 1 writes retain the legacy
    /// settle fallback through explicit internal metadata.
    /// </summary>
    internal PlannedVcpWrite ToVcpWrite(StaticSettleCompatibility compatibility)
        => new(
            Alias,
            Identity,
            GdiName,
            Setting: Code == VcpCode.InputSelect ? "input-select" : null,
            Code,
            Target,
            CurrentValue,
            VerificationPolicy.Managed)
        {
            StaticSettle = compatibility switch
            {
                StaticSettleCompatibility.InputSelectOnly when Code == VcpCode.InputSelect
                    => SettleProfile.For(Code),
                StaticSettleCompatibility.AnyCode => SettleProfile.For(Code),
                _ => null
            }
        };
}

/// <summary>
/// A configured alias excluded from writes because an earlier alias already claimed the same live
/// monitor and VCP code. This remains a warning rather than a config error: the first claim keeps
/// the established single-write behavior, while every excluded alias is visible in the report.
/// </summary>
public sealed record PlannedCollision(
    string Alias,
    string ConflictingAlias,
    byte Code,
    uint Target,
    string Detail);

/// <summary>
/// A configured alias left unwritten because several live monitors report its serial. Unlike a
/// collision this is a failure: the requested switch did not happen, and choosing a panel would be
/// a guess.
/// </summary>
public sealed record PlannedAmbiguity(string Alias, byte Code, uint Target, string Detail);

public sealed record SwitchPlan(
    string SourceLabel,
    IReadOnlyList<PlannedWrite> Writes,
    IReadOnlyList<string> SkippedNoSource,
    IReadOnlyList<string> AbsentAliases,
    IReadOnlyList<PlannedCollision> Collisions)
{
    public IReadOnlyList<PlannedAmbiguity> Ambiguous { get; init; } = [];
    public bool HasWork => Writes.Count > 0;
}

public sealed record MonitorResult(
    string Alias,
    byte Code,
    uint Target,
    SwitchOutcome Outcome,
    uint? LastRead,
    string? Detail);

public sealed record SwitchReport(IReadOnlyList<MonitorResult> Results)
{
    public bool AnyFailed => Results.Any(r => r.Outcome == SwitchOutcome.Failed);
    public bool AnyWarned => Results.Any(r =>
        r.Outcome is SwitchOutcome.Absent or
            SwitchOutcome.NotMapped or
            SwitchOutcome.Collision or
            SwitchOutcome.NoSourceOnTarget);
}

/// <param name="Verify">Poll the hardware after writing. On by default; the guarantee is the point.</param>
/// <param name="SkipUnchanged">Read before writing and skip values already correct. Used by
/// reconcile; switch leaves this off because a redundant write is cheaper than a read.</param>
/// <param name="RetryCount">Rewrite attempts for values that did not take. Never applied to an
/// auto-return, which would fight the panel's firmware forever.</param>
public sealed record ExecuteOptions(bool Verify = true, bool SkipUnchanged = false, int RetryCount = 1);

public sealed class SwitchPlanException(string message) : Exception(message);
