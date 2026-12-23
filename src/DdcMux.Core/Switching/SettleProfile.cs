namespace DdcMux.Core;

/// <summary>How long to keep polling for a written value to read back, and why.</summary>
public sealed record SettleWindow(int PollBudgetMs, int MinPollIntervalMs, string Rationale);

/// <summary>
/// Settle behaviour is a property of the VCP code, not a global constant. Measured on real
/// hardware: brightness reads back correctly on the very first read (62-75ms), while input select
/// takes 581-889ms to first correct read and ~3,850ms to become stable.
///
/// Budgets target first-correct-read rather than stability. Waiting for stability would nearly
/// quadruple the cost and still not catch an auto-return, which occurs around 10s and is handled
/// by reconciliation instead.
/// </summary>
public static class SettleProfile
{
    private static readonly SettleWindow InputSelectWindow = new(
        PollBudgetMs: 2000,
        MinPollIntervalMs: 0,
        Rationale: "Input select re-syncs the video link: measured 581-889ms to first correct " +
                   "read, with DDC unresponsive for ~800ms first. 2000ms is ~2.2x the worst " +
                   "observation and stays clear of the ~10s auto-return.");

    private static readonly SettleWindow DefaultWindow = new(
        PollBudgetMs: 300,
        MinPollIntervalMs: 0,
        Rationale: "Codes that do not re-sync the video link read back on the first attempt " +
                   "(brightness measured 62-75ms, which is the read cost itself). 300ms allows " +
                   "several ~61ms reads for a slower panel.");

    public static SettleWindow For(byte code) => code switch
    {
        VcpCode.InputSelect => InputSelectWindow,
        _ => DefaultWindow
    };

    /// <summary>
    /// Resolves only settle windows backed by completed hardware characterization. Managed
    /// verification must use this fail-closed API rather than the Phase 1 compatibility default.
    /// </summary>
    public static bool TryFor(byte code, out SettleWindow window)
    {
        switch (code)
        {
            case VcpCode.InputSelect:
                window = InputSelectWindow;
                return true;
            case VcpCode.Brightness:
                window = DefaultWindow;
                return true;
            default:
                window = null!;
                return false;
        }
    }
}
