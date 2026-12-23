using System.Globalization;
using System.Text;

namespace DdcMux.Core;

/// <summary>
/// Records genuine failures only.
///
/// v1's log reached 38KB and 766 lines because it recorded outcomes that were not faults - absent
/// monitors and panels auto-returning from a dead input. Both are warned on the console here and
/// never written, which is what keeps this file worth reading.
/// </summary>
public static class FailureLog
{
    public const int MaxBytes = 64 * 1024;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DdcMux", "ddcmux.log");

    public static void Record(SwitchReport report, string logPath)
    {
        var failures = report.Results.Where(r => r.Outcome == SwitchOutcome.Failed).ToList();
        if (failures.Count == 0) return;

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var text = new StringBuilder();
        foreach (var failure in failures)
        {
            var header = $"{timestamp} FAILED ";
            var suffix = $" VCP {VcpCode.Format(failure.Code)} expected {failure.Target} " +
                         $"got {failure.LastRead?.ToString() ?? "no reading"} - ";
            var alias = NewestContentThatFits(failure.Alias,
                MaxBytes / 2 - Encoding.UTF8.GetByteCount(header) - Encoding.UTF8.GetByteCount(suffix));
            var prefix = header + alias + suffix;
            var detail = NewestContentThatFits(failure.Detail,
                MaxBytes - Encoding.UTF8.GetByteCount(prefix) - Encoding.UTF8.GetByteCount(Environment.NewLine));

            text.Append(prefix).Append(detail).AppendLine();
        }

        Append(text, logPath);
    }

    /// <summary>
    /// Records failed managed VCP mutations. Read-only commands deliberately do not call this
    /// overload because a failed read is a command diagnostic, not a persisted mutation failure.
    /// </summary>
    public static void Record(VcpOperationReport report, string logPath)
    {
        var failures = report.Results.Where(result => result.Outcome is
            VcpOperationOutcome.Absent or
            VcpOperationOutcome.Unreadable or
            VcpOperationOutcome.Unsupported or
            VcpOperationOutcome.OutOfRange or
            VcpOperationOutcome.Collision or
            VcpOperationOutcome.Failed).ToList();
        if (failures.Count == 0) return;

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var operation = NewestContentThatFits(report.Operation, MaxBytes / 4);
        var text = new StringBuilder();
        foreach (var failure in failures)
        {
            var header = $"{timestamp} FAILED {operation} ";
            var suffix = $" VCP {VcpCode.Format(failure.Code)} expected {failure.Target?.ToString() ?? "no target"} " +
                         $"got {failure.Before?.ToString() ?? "no reading"} - ";
            var alias = NewestContentThatFits(failure.Alias,
                MaxBytes / 2 - Encoding.UTF8.GetByteCount(header) - Encoding.UTF8.GetByteCount(suffix));
            var prefix = header + alias + suffix;
            var detail = NewestContentThatFits(failure.Detail,
                MaxBytes - Encoding.UTF8.GetByteCount(prefix) - Encoding.UTF8.GetByteCount(Environment.NewLine));

            text.Append(prefix).Append(detail).AppendLine();
        }

        Append(text, logPath);
    }

    private static void Append(StringBuilder text, string logPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            TrimIfOversized(logPath);
            File.AppendAllText(logPath, text.ToString());
            TrimIfOversized(logPath);
        }
        catch (Exception)
        {
            // A locked or unwritable log must never break an operation that otherwise succeeded.
        }
    }

    private static string NewestContentThatFits(string? content, int availableBytes)
    {
        if (string.IsNullOrEmpty(content) || availableBytes <= 0) return string.Empty;
        if (Encoding.UTF8.GetByteCount(content) <= availableBytes) return content;

        var bytes = Encoding.UTF8.GetBytes(content);
        var start = bytes.Length - availableBytes;
        while (start < bytes.Length && (bytes[start] & 0b1100_0000) == 0b1000_0000) start++;

        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>
    /// Keeps the newest complete records whose UTF-8 bytes fit the cap. No dated archives - one
    /// file, strictly bounded, always readable.
    /// </summary>
    private static void TrimIfOversized(string logPath)
    {
        if (!File.Exists(logPath)) return;
        var fileLength = new FileInfo(logPath).Length;
        var endsWithNewline = EndsWithNewline(logPath);
        if (fileLength <= MaxBytes && endsWithNewline) return;

        var lines = File.ReadAllLines(logPath);
        var newlineBytes = Encoding.UTF8.GetByteCount(Environment.NewLine);
        var keptNewestFirst = new List<string>();
        var keptBytes = 0;
        var newestCompleteIndex = lines.Length - 1 - (endsWithNewline ? 0 : 1);

        for (var index = newestCompleteIndex; index >= 0; index--)
        {
            var recordBytes = Encoding.UTF8.GetByteCount(lines[index]) + newlineBytes;
            if (keptBytes + recordBytes > MaxBytes) break;

            keptNewestFirst.Add(lines[index]);
            keptBytes += recordBytes;
        }

        keptNewestFirst.Reverse();
        File.WriteAllLines(logPath, keptNewestFirst);
    }

    private static bool EndsWithNewline(string logPath)
    {
        using var stream = File.OpenRead(logPath);
        if (stream.Length == 0) return true;

        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() == '\n';
    }
}
