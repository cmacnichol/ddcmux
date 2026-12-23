using System.Text.Json;
using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Cli;

/// <summary>Writes one source-generated JSON document to stdout for each command result.</summary>
public static class JsonReporter
{
    public static void WriteReport(SwitchReport report, string? failureLogPath = null)
    {
        Write(new JsonSwitchResponse(
            report.AnyFailed,
            report.Results.Select(result => new JsonMonitorResult(
                result.Alias,
                VcpCode.Format(result.Code),
                result.Target,
                result.Outcome.ToString(),
                result.Detail)).ToArray()),
            CliJsonContext.Default.JsonSwitchResponse);

        // Match the human reporter: an empty report returns before logging.
        if (report.Results.Count > 0)
            FailureLog.Record(report, failureLogPath ?? FailureLog.DefaultPath);
    }

    public static void WriteList(IReadOnlyList<DiscoveredMonitor> monitors) =>
        WriteList(monitors.Select(monitor => new JsonListedMonitor(
            "-", monitor.Identity.EdidSerial, monitor.Identity.Model, monitor.Identity.Uid)).ToArray());

    public static void WriteList(IReadOnlyList<JsonListedMonitor> monitors) =>
        Write(new JsonListResponse(monitors), CliJsonContext.Default.JsonListResponse);

    public static void WriteProfiles(JsonProfilesResponse response) =>
        Write(response, CliJsonContext.Default.JsonProfilesResponse);

    public static void WriteStatus(JsonStatusResponse response) =>
        Write(response, CliJsonContext.Default.JsonStatusResponse);

    public static void WriteDoctor(IReadOnlyList<DoctorFinding> findings) =>
        Write(new JsonDoctorResponse(
            findings.Where(finding => !finding.Ok).Select(finding => finding.Detail).ToArray(),
            findings.Where(finding => finding.Ok).Select(finding => finding.Detail).ToArray()),
            CliJsonContext.Default.JsonDoctorResponse);

    public static void WriteSelfTest(SelfTestReport report) =>
        Write(
            new JsonSelfTestResponse(
                report.AnyFailed,
                report.Results.Select(result => new JsonSelfTestRow(
                    result.Alias,
                    result.Serial,
                    result.Outcome.ToString(),
                    result.Detail)).ToArray()),
            CliJsonContext.Default.JsonSelfTestResponse);

    public static void WriteVcp(JsonVcpResponse response) =>
        Write(response, CliJsonContext.Default.JsonVcpResponse);

    public static void WriteError(JsonErrorResponse response) =>
        WriteError(response, Console.Out);

    public static void WriteError(JsonErrorResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonErrorResponse, output);

    public static void WriteSettingsInspect(JsonSettingsInspectResponse response) =>
        WriteSettingsInspect(response, Console.Out);

    public static void WriteSettingsInspect(JsonSettingsInspectResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsInspectResponse, output);

    public static void WriteSettingsAdjust(JsonSettingsAdjustResponse response) =>
        WriteSettingsAdjust(response, Console.Out);

    public static void WriteSettingsAdjust(JsonSettingsAdjustResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsAdjustResponse, output);

    public static void WriteSettingsCycle(JsonSettingsCycleResponse response) =>
        WriteSettingsCycle(response, Console.Out);

    public static void WriteSettingsCycle(JsonSettingsCycleResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsCycleResponse, output);

    public static void WriteSettingsProfiles(JsonSettingsProfilesResponse response) =>
        WriteSettingsProfiles(response, Console.Out);

    public static void WriteSettingsProfiles(JsonSettingsProfilesResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsProfilesResponse, output);

    public static void WriteSettingsCapture(JsonSettingsCaptureResponse response) =>
        WriteSettingsCapture(response, Console.Out);

    public static void WriteSettingsCapture(JsonSettingsCaptureResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsCaptureResponse, output);

    public static void WriteSettingsApply(JsonSettingsApplyResponse response) =>
        WriteSettingsApply(response, Console.Out);

    public static void WriteSettingsApply(JsonSettingsApplyResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsApplyResponse, output);

    public static void WriteSettingsDelete(JsonSettingsDeleteResponse response) =>
        WriteSettingsDelete(response, Console.Out);

    public static void WriteSettingsDelete(JsonSettingsDeleteResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsDeleteResponse, output);

    public static void WriteSettingsExport(JsonSettingsExportResponse response) =>
        WriteSettingsExport(response, Console.Out);

    public static void WriteSettingsExport(JsonSettingsExportResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsExportResponse, output);

    public static void WriteSettingsDiff(JsonSettingsDiffResponse response) =>
        WriteSettingsDiff(response, Console.Out);

    public static void WriteSettingsDiff(JsonSettingsDiffResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsDiffResponse, output);

    public static void WriteSettingsImport(JsonSettingsImportResponse response) =>
        WriteSettingsImport(response, Console.Out);

    public static void WriteSettingsImport(JsonSettingsImportResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonSettingsImportResponse, output);

    public static void WritePower(JsonPowerResponse response) =>
        WritePower(response, Console.Out);

    public static void WritePower(JsonPowerResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonPowerResponse, output);

    public static void WriteIdentify(JsonIdentifyResponse response) =>
        WriteIdentify(response, Console.Out);

    public static void WriteIdentify(JsonIdentifyResponse response, TextWriter output) =>
        Write(response, CliJsonContext.Default.JsonIdentifyResponse, output);

    private static void Write<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        => Write(value, typeInfo, Console.Out);

    private static void Write<T>(
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        TextWriter output)
    {
        output.Write(JsonSerializer.Serialize(value, typeInfo));
        output.WriteLine();
    }
}
