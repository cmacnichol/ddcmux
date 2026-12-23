using System.Text;

namespace DdcMux.Core.Tests;

public class FailureLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ddcmuxlog-" + Guid.NewGuid().ToString("N"));
    private string LogPath => Path.Combine(_dir, "ddcmux.log");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static SwitchReport ReportWith(params SwitchOutcome[] outcomes)
        => new(outcomes.Select((o, i) =>
            new MonitorResult($"Monitor{i}", VcpCode.InputSelect, 18, o, 15, $"detail {o}")).ToList());

    private static VcpOperationReport VcpReportWith(params VcpOperationOutcome[] outcomes)
        => new("brightness", outcomes.Select((outcome, index) =>
            new VcpOperationResult(
                $"Monitor{index}",
                $"serial-{index}",
                "Brightness",
                VcpCode.Brightness,
                20,
                50,
                100,
                outcome,
                $"detail {outcome}")).ToList());

    [Fact]
    public void WritesNothingWhenThereAreNoFailures()
    {
        FailureLog.Record(ReportWith(
            SwitchOutcome.Applied, SwitchOutcome.AlreadyCorrect, SwitchOutcome.Recovered), LogPath);

        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void DoesNotLogAbsentOrNoSourceOnTarget()
    {
        // The v1 mistake: 766 lines recording things that were not faults.
        FailureLog.Record(ReportWith(SwitchOutcome.Absent, SwitchOutcome.NoSourceOnTarget), LogPath);
        Assert.False(File.Exists(LogPath));
    }

    [Theory]
    [InlineData(VcpOperationOutcome.Failed)]
    [InlineData(VcpOperationOutcome.Absent)]
    [InlineData(VcpOperationOutcome.Unreadable)]
    [InlineData(VcpOperationOutcome.Unsupported)]
    [InlineData(VcpOperationOutcome.OutOfRange)]
    [InlineData(VcpOperationOutcome.Collision)]
    public void LogsManagedVcpMutationFailures(VcpOperationOutcome outcome)
    {
        FailureLog.Record(VcpReportWith(outcome), LogPath);

        var line = Assert.Single(File.ReadAllLines(LogPath));
        Assert.Contains($"FAILED brightness Monitor0 VCP 10 expected 50 got 20 - detail {outcome}", line);
    }

    [Theory]
    [InlineData(VcpOperationOutcome.AlreadyCorrect)]
    [InlineData(VcpOperationOutcome.Applied)]
    [InlineData(VcpOperationOutcome.Recovered)]
    [InlineData(VcpOperationOutcome.AcknowledgedUnverifiable)]
    [InlineData(VcpOperationOutcome.Excluded)]
    public void DoesNotLogNonFailureVcpOutcomes(VcpOperationOutcome outcome)
    {
        FailureLog.Record(VcpReportWith(outcome), LogPath);

        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void PreservesTheExactSwitchFailureRow()
    {
        FailureLog.Record(new SwitchReport([
            new MonitorResult("Main", VcpCode.InputSelect, 18, SwitchOutcome.Failed, 15, "write rejected")
        ]), LogPath);

        var actual = File.ReadAllText(LogPath);
        var timestamp = actual[..19];
        var expected = $"{timestamp} FAILED Main VCP 60 expected 18 got 15 - write rejected{Environment.NewLine}";
        Assert.Equal(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    }

    [Fact]
    public void TrimsAnOversizedVcpOperationWhileKeepingTheNewestOperationAndFailure()
    {
        const string newestOperation = "brightness-operation-tail";
        var report = new VcpOperationReport(new string('x', FailureLog.MaxBytes) + newestOperation, [
            new VcpOperationResult(
                "Main", "serial", "Brightness", VcpCode.Brightness, 20, 50, 100,
                VcpOperationOutcome.Failed, "write rejected")
        ]);

        FailureLog.Record(report, LogPath);

        var text = File.ReadAllText(LogPath);
        Assert.True(new FileInfo(LogPath).Length <= FailureLog.MaxBytes);
        Assert.Contains(newestOperation, text);
        Assert.Contains("Main", text);
        Assert.Contains("write rejected", text);
    }

    [Fact]
    public void LogsOnlyTheFailedEntries()
    {
        FailureLog.Record(ReportWith(
            SwitchOutcome.Applied, SwitchOutcome.Failed, SwitchOutcome.Absent), LogPath);

        var text = File.ReadAllText(LogPath);
        Assert.Contains("Monitor1", text);      // the Failed one
        Assert.DoesNotContain("Monitor0", text);
        Assert.DoesNotContain("Monitor2", text);
    }

    [Fact]
    public void EachEntryCarriesATimestampAndTheDetail()
    {
        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);

        var line = File.ReadAllLines(LogPath).First(l => l.Contains("Monitor0"));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}", line);   // ISO-ish date first
        Assert.Contains("detail Failed", line);
        Assert.Contains("60", line);                    // the VCP code
    }

    [Fact]
    public void AppendsRatherThanOverwriting()
    {
        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);
        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);

        Assert.Equal(2, File.ReadAllLines(LogPath).Count(l => l.Contains("Monitor0")));
    }

    [Fact]
    public void CreatesTheDirectoryIfNeeded()
    {
        var nested = Path.Combine(_dir, "deep", "ddcmux.log");
        FailureLog.Record(ReportWith(SwitchOutcome.Failed), nested);
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void TrimsAfterAnAppendCrossesTheCap()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(LogPath, new string('x', FailureLog.MaxBytes - 3) + Environment.NewLine);

        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);

        Assert.True(new FileInfo(LogPath).Length <= FailureLog.MaxBytes);
        Assert.Contains("Monitor0", File.ReadAllText(LogPath));
    }

    [Fact]
    public void TrimsASingleOversizedFailedDetailToItsNewestContent()
    {
        const string newestDetail = "newest failure detail";
        var detail = new string('x', FailureLog.MaxBytes) + newestDetail;
        var report = new SwitchReport([
            new MonitorResult("Monitor0", VcpCode.InputSelect, 18, SwitchOutcome.Failed, 15, detail)
        ]);

        FailureLog.Record(report, LogPath);

        var text = File.ReadAllText(LogPath);
        Assert.True(new FileInfo(LogPath).Length <= FailureLog.MaxBytes);
        Assert.Contains("Monitor0", text);
        Assert.Contains(newestDetail, text);
    }

    [Fact]
    public void TrimsAnOversizedAliasWhileKeepingIdentityAndNewestDetail()
    {
        const string newestAlias = "monitor-identity-tail";
        const string newestDetail = "newest failure detail";
        var alias = new string('x', FailureLog.MaxBytes) + newestAlias;
        var report = new SwitchReport([
            new MonitorResult(alias, VcpCode.InputSelect, 18, SwitchOutcome.Failed, 15, newestDetail)
        ]);

        FailureLog.Record(report, LogPath);

        var text = File.ReadAllText(LogPath);
        Assert.True(new FileInfo(LogPath).Length <= FailureLog.MaxBytes);
        Assert.Contains(newestAlias, text);
        Assert.Contains(newestDetail, text);
    }

    [Fact]
    public void RetainsNewestCompleteRecordsWhenSeveralNearCapFailuresArrive()
    {
        var failures = Enumerable.Range(0, 3)
            .Select(index => new MonitorResult(
                $"Monitor{index}",
                VcpCode.InputSelect,
                18,
                SwitchOutcome.Failed,
                15,
                new string('x', FailureLog.MaxBytes) + $"record-{index}-tail"))
            .ToArray();

        FailureLog.Record(new SwitchReport(failures), LogPath);

        Assert.True(
            new FileInfo(LogPath).Length <= FailureLog.MaxBytes,
            $"log is {new FileInfo(LogPath).Length} bytes, cap is {FailureLog.MaxBytes}");
        var line = Assert.Single(File.ReadAllLines(LogPath));
        Assert.Contains("Monitor2", line);
        Assert.Contains("record-2-tail", line);
        Assert.DoesNotContain("record-0-tail", line);
        Assert.DoesNotContain("record-1-tail", line);
    }

    [Fact]
    public void DiscardsAnUnterminatedCrashTailBeforeAppending()
    {
        Directory.CreateDirectory(_dir);
        const string crashTail = "unterminated-crash-tail";
        var completeRecord = new string('x', FailureLog.MaxBytes - 8);
        File.WriteAllText(LogPath, completeRecord + Environment.NewLine + crashTail);
        Assert.True(new FileInfo(LogPath).Length > FailureLog.MaxBytes);

        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);

        var text = File.ReadAllText(LogPath);
        Assert.True(new FileInfo(LogPath).Length <= FailureLog.MaxBytes);
        Assert.DoesNotContain(crashTail, text);
        Assert.Contains("Monitor0", text);
    }

    [Fact]
    public void TrimsToTheNewestHalfWhenOverTheCap()
    {
        Directory.CreateDirectory(_dir);

        // Seed well past the cap with identifiable old lines.
        var filler = string.Join(Environment.NewLine,
            Enumerable.Range(0, 4000).Select(i => $"2020-01-01 old line {i}")) +
            Environment.NewLine;
        File.WriteAllText(LogPath, filler);
        Assert.True(new FileInfo(LogPath).Length > FailureLog.MaxBytes);

        FailureLog.Record(ReportWith(SwitchOutcome.Failed), LogPath);

        var after = new FileInfo(LogPath).Length;
        Assert.True(after <= FailureLog.MaxBytes, $"log is {after} bytes, cap is {FailureLog.MaxBytes}");

        var lines = File.ReadAllLines(LogPath);
        Assert.Contains(lines, l => l.Contains("Monitor0"));                    // new entry survived
        Assert.DoesNotContain(lines, l => l.Contains("old line 0"));            // oldest dropped
        Assert.Contains(lines, l => l.Contains("old line 3999"));               // newest old kept
    }

    [Fact]
    public void NeverThrowsWhenTheLogCannotBeWritten()
    {
        // A locked or read-only log must not break a switch that otherwise worked.
        var directoryAsFile = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(directoryAsFile);

        // Passing a directory where a file is expected: Record must swallow it.
        var ex = Record.Exception(() =>
            FailureLog.Record(ReportWith(SwitchOutcome.Failed), directoryAsFile));

        Assert.Null(ex);
        Assert.True(Directory.Exists(directoryAsFile), "the directory must be left intact");
    }
}
