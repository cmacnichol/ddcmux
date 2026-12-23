using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class JsonOutputTests
{
    public static TheoryData<string, Action<TextWriter>, string, string?, string?> PhaseTwoResponseRoots =>
        new()
        {
            {
                "settings inspect",
                output => JsonReporter.WriteSettingsInspect(
                    new JsonSettingsInspectResponse(
                    [
                        new JsonSettingsMonitor("Main", "1002", "Q27G2G4",
                        [new JsonSettingReading("power", "D6", false, null, null, false, null)])
                    ]), output),
                "monitors", "D6", "\"detail\":null"
            },
            {
                "settings adjust",
                output => JsonReporter.WriteSettingsAdjust(
                    new JsonSettingsAdjustResponse(false,
                    [new JsonVcpOperationRow("Main", "1002", "brightness", "10", null, 42, null,
                        "Applied", null)]), output),
                "results", "10", "\"detail\":null"
            },
            {
                "settings cycle",
                output => JsonReporter.WriteSettingsCycle(
                    new JsonSettingsCycleResponse(false,
                    [new JsonVcpOperationRow("Main", "1002", null, "10", null, null, null,
                        "Unsupported", null)]), output),
                "results", "10", "\"setting\":null"
            },
            {
                "settings profiles",
                output => JsonReporter.WriteSettingsProfiles(
                    new JsonSettingsProfilesResponse([new JsonSettingsProfileRow("desk", 1, 1)]), output),
                "profiles", null, null
            },
            {
                "settings capture",
                output => JsonReporter.WriteSettingsCapture(
                    new JsonSettingsCaptureResponse("desk", true, 1, 1,
                    [new JsonCapturedSettingRow("Main", "1002", "brightness", "10", true, 42, 100, null)]), output),
                "results", "10", "\"detail\":null"
            },
            {
                "settings apply",
                output => JsonReporter.WriteSettingsApply(
                    new JsonSettingsApplyResponse("desk", false,
                    [new JsonVcpOperationRow("Main", "1002", "brightness", "10", 42, 42, 100,
                        "AlreadyCorrect", null)]), output),
                "results", "10", "\"detail\":null"
            },
            {
                "settings delete",
                output => JsonReporter.WriteSettingsDelete(new JsonSettingsDeleteResponse("desk", true), output),
                "profile", null, null
            },
            {
                "settings export",
                output => JsonReporter.WriteSettingsExport(
                    new JsonSettingsExportResponse("snapshot.json", 1, 1, 1,
                    [new JsonSettingsMonitor("Main", "1002", "Q27G2G4",
                    [new JsonSettingReading("brightness", "10", true, 42, 100, true, null)])]), output),
                "path", "10", "\"detail\":null"
            },
            {
                "settings diff",
                output => JsonReporter.WriteSettingsDiff(
                    new JsonSettingsDiffResponse(false, false,
                    [new JsonSettingsDiffRow("Main", "1002", "brightness", "10", 42, 42, 100,
                        false, "AlreadyCorrect", null)]), output),
                "results", "10", "\"detail\":null"
            },
            {
                "settings import",
                output => JsonReporter.WriteSettingsImport(
                    new JsonSettingsImportResponse("snapshot.json", false, false,
                    [new JsonVcpOperationRow("Main", "1002", "input-select", "60", 15, 15, 255,
                        "Excluded", null)]), output),
                "path", "60", "\"detail\":null"
            },
            {
                "power",
                output => JsonReporter.WritePower(
                    new JsonPowerResponse("off", false,
                    [new JsonVcpOperationRow("Main", "1002", "power", "D6", 1, 4, null,
                        "AcknowledgedUnverifiable", null)]), output),
                "action", "D6", "\"maximum\":null"
            },
            {
                "identify",
                output => JsonReporter.WriteIdentify(
                    new JsonIdentifyResponse(false,
                    [new JsonIdentificationRow("Main", "1002", "Q27G2G4", "BrightnessFallback", 3,
                        "Restored", null)]), output),
                "results", null, "\"detail\":null"
            }
        };

    [Theory]
    [MemberData(nameof(PhaseTwoResponseRoots))]
    public void EveryPhaseTwoResponseRootWritesOneSourceGeneratedCamelCaseDocument(
        string command,
        Action<TextWriter> write,
        string requiredRoot,
        string? expectedVcp,
        string? retainedNullField)
    {
        var stdout = new StringWriter();

        write(stdout);

        var documentText = Assert.Single(
            stdout.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var json = JsonDocument.Parse(documentText);
        Assert.True(
            json.RootElement.TryGetProperty(requiredRoot, out _),
            $"{command} must retain its command-specific '{requiredRoot}' root property.");
        Assert.DoesNotContain(requiredRoot[0].ToString().ToUpperInvariant() + requiredRoot[1..], documentText, StringComparison.Ordinal);
        if (expectedVcp is not null)
            Assert.Contains("\"vcp\":\"" + expectedVcp + "\"", documentText, StringComparison.Ordinal);
        if (retainedNullField is not null)
            Assert.Contains(retainedNullField, documentText, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonReporterWritesAParseableListDocument()
    {
        var document = Capture(json: true, () => JsonReporter.WriteList(
        [
            new DiscoveredMonitor(
                new MonitorIdentity("1002", "Q27G2G4", 268),
                "\\\\.\\DISPLAY1\\Monitor0", "Q27G2G4", "", null, true)
        ])).Stdout;

        using var json = JsonDocument.Parse(document);
        var monitor = Assert.Single(json.RootElement.GetProperty("monitors").EnumerateArray());
        Assert.Equal("1002", monitor.GetProperty("edidSerial").GetString());
    }

    [Fact]
    public void SwitchJsonEmitsNamedOutcomesAndPerMonitorResults()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var output = Capture(json: true, () =>
            Assert.Equal(
                ExitCode.Ok,
                SwitchCommand.Run(JsonArgs("switch", "Work"), ContextFor(hardware, SwitchConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.False(json.RootElement.GetProperty("anyFailed").GetBoolean());
        var result = Assert.Single(json.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("TopLeft", result.GetProperty("alias").GetString());
        Assert.Equal("60", result.GetProperty("vcp").GetString());
        Assert.Equal(18u, result.GetProperty("target").GetUInt32());
        Assert.Equal("Applied", result.GetProperty("outcome").GetString());
    }

    [Fact]
    public void JsonReporterWritesExactSettingsInspectDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsInspect(
            new JsonSettingsInspectResponse(
            [
                new JsonSettingsMonitor("TopLeft", "1002", "Q27G2G4",
                [
                    new JsonSettingReading("brightness", "10", true, 42, 100, true, null),
                    new JsonSettingReading("power", "D6", false, null, null, false,
                        "The monitor did not answer this setting read.")
                ])
            ])));

        Assert.Equal(
            "{\"monitors\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"model\":\"Q27G2G4\",\"settings\":[{\"name\":\"brightness\",\"vcp\":\"10\",\"readable\":true,\"value\":42,\"maximum\":100,\"writeEnabled\":true,\"detail\":null},{\"name\":\"power\",\"vcp\":\"D6\",\"readable\":false,\"value\":null,\"maximum\":null,\"writeEnabled\":false,\"detail\":\"The monitor did not answer this setting read.\"}]}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsAdjustDocumentForEveryGenericOutcome()
    {
        var outcomes = Enum.GetNames<VcpOperationOutcome>();
        var output = Capture(json: true, () => JsonReporter.WriteSettingsAdjust(
            new JsonSettingsAdjustResponse(
                AnyFailed: true,
                outcomes.Select((outcome, index) => new JsonVcpOperationRow(
                    "TopLeft", "1002", "brightness", "D6", (uint)index, (uint)(index + 1), 100,
                    outcome, index == 0 ? null : "detail-" + index)).ToArray())));

        Assert.Equal(
            "{\"anyFailed\":true,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":0,\"target\":1,\"maximum\":100,\"outcome\":\"AlreadyCorrect\",\"detail\":null},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":1,\"target\":2,\"maximum\":100,\"outcome\":\"Applied\",\"detail\":\"detail-1\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":2,\"target\":3,\"maximum\":100,\"outcome\":\"Recovered\",\"detail\":\"detail-2\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":3,\"target\":4,\"maximum\":100,\"outcome\":\"AcknowledgedUnverifiable\",\"detail\":\"detail-3\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":4,\"target\":5,\"maximum\":100,\"outcome\":\"Failed\",\"detail\":\"detail-4\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":5,\"target\":6,\"maximum\":100,\"outcome\":\"Absent\",\"detail\":\"detail-5\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":6,\"target\":7,\"maximum\":100,\"outcome\":\"Unreadable\",\"detail\":\"detail-6\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":7,\"target\":8,\"maximum\":100,\"outcome\":\"Unsupported\",\"detail\":\"detail-7\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":8,\"target\":9,\"maximum\":100,\"outcome\":\"OutOfRange\",\"detail\":\"detail-8\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":9,\"target\":10,\"maximum\":100,\"outcome\":\"Collision\",\"detail\":\"detail-9\"},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"D6\",\"before\":10,\"target\":11,\"maximum\":100,\"outcome\":\"Excluded\",\"detail\":\"detail-10\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsCycleDocumentWithNullableOperationFields()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsCycle(
            new JsonSettingsCycleResponse(false,
            [new JsonVcpOperationRow("TopLeft", "1002", null, "10", null, null, null,
                "Unsupported", "Setting is not available for cycle.")])));

        Assert.Equal(
            "{\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":null,\"vcp\":\"10\",\"before\":null,\"target\":null,\"maximum\":null,\"outcome\":\"Unsupported\",\"detail\":\"Setting is not available for cycle.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactPowerOnDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WritePower(
            new JsonPowerResponse(
                "on",
                AnyFailed: false,
                [new JsonVcpOperationRow("TopLeft", "1002", "power", "D6", 4, 1, null,
                    "Applied", null)])));

        Assert.Equal(
            "{\"action\":\"on\",\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"power\",\"vcp\":\"D6\",\"before\":4,\"target\":1,\"maximum\":null,\"outcome\":\"Applied\",\"detail\":null}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactIdentificationDocumentForEveryMethodAndOutcome()
    {
        var output = Capture(json: true, () => JsonReporter.WriteIdentify(
            new JsonIdentifyResponse(
                AnyFailed: true,
                [
                    new JsonIdentificationRow("TopLeft", "1002", "Q27G2G4", "Overlay", 3, "Displayed", null),
                    new JsonIdentificationRow("TopRight", "1001", "Q27G2G4", "BrightnessFallback", 5, "Restored", "Brightness restored."),
                    new JsonIdentificationRow("Bottom", "3806", "Q27G2G4", "Unavailable", 1, "Failed", "No identification method is available.")
                ])));

        Assert.Equal(
            "{\"anyFailed\":true,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"model\":\"Q27G2G4\",\"method\":\"Overlay\",\"durationSeconds\":3,\"outcome\":\"Displayed\",\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"model\":\"Q27G2G4\",\"method\":\"BrightnessFallback\",\"durationSeconds\":5,\"outcome\":\"Restored\",\"detail\":\"Brightness restored.\"},{\"alias\":\"Bottom\",\"edidSerial\":\"3806\",\"model\":\"Q27G2G4\",\"method\":\"Unavailable\",\"durationSeconds\":1,\"outcome\":\"Failed\",\"detail\":\"No identification method is available.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactAcknowledgedPowerOffDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WritePower(
            new JsonPowerResponse(
                "off",
                AnyFailed: false,
                [new JsonVcpOperationRow("TopLeft", "1002", "power", "D6", 1, 4, null,
                    "AcknowledgedUnverifiable", "Write was acknowledged but cannot be read-back verified.")])));

        Assert.Equal(
            "{\"action\":\"off\",\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"power\",\"vcp\":\"D6\",\"before\":1,\"target\":4,\"maximum\":null,\"outcome\":\"AcknowledgedUnverifiable\",\"detail\":\"Write was acknowledged but cannot be read-back verified.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactPowerToggleDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WritePower(
            new JsonPowerResponse(
                "toggle",
                AnyFailed: false,
                [new JsonVcpOperationRow("TopLeft", "1002", "power", "D6", 4, 1, null,
                    "Applied", null)])));

        Assert.Equal(
            "{\"action\":\"toggle\",\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"power\",\"vcp\":\"D6\",\"before\":4,\"target\":1,\"maximum\":null,\"outcome\":\"Applied\",\"detail\":null}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactMixedPowerFailureDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WritePower(
            new JsonPowerResponse(
                "off",
                AnyFailed: true,
                [
                    new JsonVcpOperationRow("TopLeft", "1002", "power", "D6", 1, 4, null,
                        "AcknowledgedUnverifiable", null),
                    new JsonVcpOperationRow("TopRight", "1001", "power", "D6", 1, 4, null,
                        "Failed", "The monitor rejected the write.")
                ])));

        Assert.Equal(
            "{\"action\":\"off\",\"anyFailed\":true,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"power\",\"vcp\":\"D6\",\"before\":1,\"target\":4,\"maximum\":null,\"outcome\":\"AcknowledgedUnverifiable\",\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"setting\":\"power\",\"vcp\":\"D6\",\"before\":1,\"target\":4,\"maximum\":null,\"outcome\":\"Failed\",\"detail\":\"The monitor rejected the write.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsProfilesDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsProfiles(
            new JsonSettingsProfilesResponse(
            [
                new JsonSettingsProfileRow("desk", 2, 5),
                new JsonSettingsProfileRow("night", 1, 2)
            ])));

        Assert.Equal(
            "{\"profiles\":[{\"name\":\"desk\",\"monitorCount\":2,\"settingCount\":5},{\"name\":\"night\",\"monitorCount\":1,\"settingCount\":2}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSuccessfulSettingsCaptureDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsCapture(
            new JsonSettingsCaptureResponse(
                "desk", true, 2, 2,
                [
                    new JsonCapturedSettingRow("TopLeft", "1002", "brightness", "10", true, 42, 100, null),
                    new JsonCapturedSettingRow("TopRight", "1001", "contrast", "12", true, 55, 100, null)
                ])));

        Assert.Equal(
            "{\"profile\":\"desk\",\"saved\":true,\"monitorsUpdated\":2,\"settingsCaptured\":2,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"10\",\"readable\":true,\"value\":42,\"maximum\":100,\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"setting\":\"contrast\",\"vcp\":\"12\",\"readable\":true,\"value\":55,\"maximum\":100,\"detail\":null}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSuccessfulSettingsApplyDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsApply(
            new JsonSettingsApplyResponse(
                "desk", false,
                [new JsonVcpOperationRow("TopLeft", "1002", "brightness", "10", 42, 42, 100,
                    "AlreadyCorrect", null)])));

        Assert.Equal(
            "{\"profile\":\"desk\",\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"10\",\"before\":42,\"target\":42,\"maximum\":100,\"outcome\":\"AlreadyCorrect\",\"detail\":null}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactPartialSettingsApplyDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsApply(
            new JsonSettingsApplyResponse(
                "desk", true,
                [
                    new JsonVcpOperationRow("TopLeft", "1002", "brightness", "10", 42, 60, 100, "Applied", null),
                    new JsonVcpOperationRow("TopRight", "1001", "brightness", "10", null, 60, null, "Unreadable", "Read failed.")
                ])));

        Assert.Equal(
            "{\"profile\":\"desk\",\"anyFailed\":true,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"10\",\"before\":42,\"target\":60,\"maximum\":100,\"outcome\":\"Applied\",\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"setting\":\"brightness\",\"vcp\":\"10\",\"before\":null,\"target\":60,\"maximum\":null,\"outcome\":\"Unreadable\",\"detail\":\"Read failed.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactFailedAtomicSettingsCaptureDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsCapture(
            new JsonSettingsCaptureResponse(
                "desk", false, 0, 0,
                [
                    new JsonCapturedSettingRow("TopLeft", "1002", "brightness", "10", true, 42, 100, null),
                    new JsonCapturedSettingRow("TopRight", "1001", "brightness", "10", false, null, null, "Read failed.")
                ])));

        Assert.Equal(
            "{\"profile\":\"desk\",\"saved\":false,\"monitorsUpdated\":0,\"settingsCaptured\":0,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"10\",\"readable\":true,\"value\":42,\"maximum\":100,\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"setting\":\"brightness\",\"vcp\":\"10\",\"readable\":false,\"value\":null,\"maximum\":null,\"detail\":\"Read failed.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsDeleteDocument()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsDelete(
            new JsonSettingsDeleteResponse("desk", true)));

        Assert.Equal(
            "{\"profile\":\"desk\",\"deleted\":true}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsExportDocumentWithReadableAndUnreadableRows()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsExport(
            new JsonSettingsExportResponse(
                Path.GetFullPath("snapshot.json"), 1, 1, 1,
                [new JsonSettingsMonitor("TopLeft", "1002", "Q27G2G4",
                [
                    new JsonSettingReading("brightness", "10", true, 42, 100, true, null),
                    new JsonSettingReading("contrast", "12", false, null, null, false, "Read failed.")
                ])])));

        Assert.Equal(
            "{\"path\":\"" + JsonEncoded(Path.GetFullPath("snapshot.json")) + "\",\"schemaVersion\":1,\"monitorCount\":1,\"settingCount\":1,\"monitors\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"model\":\"Q27G2G4\",\"settings\":[{\"name\":\"brightness\",\"vcp\":\"10\",\"readable\":true,\"value\":42,\"maximum\":100,\"writeEnabled\":true,\"detail\":null},{\"name\":\"contrast\",\"vcp\":\"12\",\"readable\":false,\"value\":null,\"maximum\":null,\"writeEnabled\":false,\"detail\":\"Read failed.\"}]}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void JsonReporterWritesExactSettingsDiffDocumentForUnchangedChangedAndFailedRows()
    {
        var output = Capture(json: true, () => JsonReporter.WriteSettingsDiff(
            new JsonSettingsDiffResponse(
                AnyChanged: true,
                AnyFailed: true,
                [
                    new JsonSettingsDiffRow("TopLeft", "1002", "brightness", "10", 42, 42, 100, false, "AlreadyCorrect", null),
                    new JsonSettingsDiffRow("TopLeft", "1002", "contrast", "12", 40, 60, 100, true, "Applied", null),
                    new JsonSettingsDiffRow("TopRight", "1001", "brightness", "10", null, 60, null, false, "Unreadable", "Read failed.")
                ])));

        Assert.Equal(
            "{\"anyChanged\":true,\"anyFailed\":true,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"brightness\",\"vcp\":\"10\",\"current\":42,\"target\":42,\"maximum\":100,\"changed\":false,\"outcome\":\"AlreadyCorrect\",\"detail\":null},{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"contrast\",\"vcp\":\"12\",\"current\":40,\"target\":60,\"maximum\":100,\"changed\":true,\"outcome\":\"Applied\",\"detail\":null},{\"alias\":\"TopRight\",\"edidSerial\":\"1001\",\"setting\":\"brightness\",\"vcp\":\"10\",\"current\":null,\"target\":60,\"maximum\":null,\"changed\":false,\"outcome\":\"Unreadable\",\"detail\":\"Read failed.\"}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Theory]
    [InlineData(false, "Excluded")]
    [InlineData(true, "Applied")]
    public void JsonReporterWritesExactSettingsImportDocumentForDefaultExclusionAndExplicitInputOptIn(
        bool includedInput,
        string outcome)
    {
        var normalizedPath = Path.GetFullPath(Path.Combine("snapshots", "..", "snapshot.json"));
        var output = Capture(json: true, () => JsonReporter.WriteSettingsImport(
            new JsonSettingsImportResponse(
                normalizedPath,
                includedInput,
                AnyFailed: false,
                [new JsonVcpOperationRow("TopLeft", "1002", "input-select", "60", 18, 15, 255, outcome,
                    includedInput ? null : "Excluded unless --include-input is specified.")])));

        Assert.Equal(
            "{\"path\":\"" + JsonEncoded(normalizedPath) + "\",\"includedInput\":" + includedInput.ToString().ToLowerInvariant() + ",\"anyFailed\":false,\"results\":[{\"alias\":\"TopLeft\",\"edidSerial\":\"1002\",\"setting\":\"input-select\",\"vcp\":\"60\",\"before\":18,\"target\":15,\"maximum\":255,\"outcome\":\"" + outcome + "\",\"detail\":" + (includedInput ? "null" : "\"Excluded unless --include-input is specified.\"") + "}]}" + Environment.NewLine,
            output.Stdout);
    }

    [Fact]
    public void NoVerifyRawSetWithAnUnacknowledgedWriteReportsFailedJsonAndExitCode()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new FalseReturningWriteHardware(inner);
        var context = ContextFor(inner, StatusConfig()) with { Hardware = hardware };
        var logPath = Path.Combine(Path.GetTempPath(), $"ddcmux-noack-{Guid.NewGuid():N}.log");
        CapturedOutput output;
        try
        {
            output = Capture(json: true, () =>
                Assert.Equal(
                    ExitCode.Partial,
                    RawCommand.RunSet(
                        new ParsedArgs("set", ["TopLeft", "10", "80"], NoVerify: true, Json: true, Help: false),
                        () => context,
                        logPath)));
            Assert.Contains("did not acknowledge the write", File.ReadAllText(logPath));
        }
        finally
        {
            File.Delete(logPath);
        }

        using var json = JsonDocument.Parse(output.Stdout);
        var result = Assert.Single(json.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("Failed", result.GetProperty("outcome").GetString());
        Assert.Contains("did not acknowledge the write", result.GetProperty("detail").GetString());
        Assert.Equal(80u, inner.PanelBySerial("1002").Values[VcpCode.Brightness]);
        Assert.Equal(0, inner.ReadCalls);
    }

    [Fact]
    public void StatusJsonRepresentsUnreadableMonitorsInsteadOfOmittingThem()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var output = Capture(json: true, () =>
            Assert.Equal(
                ExitCode.Ok,
                StatusCommand.Run(JsonArgs("status"), ContextFor(hardware, StatusConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        var monitor = json.RootElement.GetProperty("monitors").EnumerateArray()
            .Single(element => element.GetProperty("alias").GetString() == "TopLeft");
        Assert.Equal("TopLeft", monitor.GetProperty("alias").GetString());
        Assert.Equal("Q27G2G4", monitor.GetProperty("model").GetString());
        Assert.False(monitor.GetProperty("reachable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, monitor.GetProperty("value").ValueKind);
        Assert.Equal(JsonValueKind.Null, monitor.GetProperty("source").ValueKind);
    }

    [Fact]
    public void ListJsonEmitsStableMonitorIdentityFields()
    {
        var output = Capture(json: true, () =>
            Assert.Equal(
                ExitCode.Ok,
                ListCommand.Run(JsonArgs("list"), ContextFor(FakeHardware.ThreeMonitorRig(), StatusConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        var monitor = json.RootElement.GetProperty("monitors").EnumerateArray()
            .Single(element => element.GetProperty("alias").GetString() == "TopLeft");
        Assert.Equal("TopLeft", monitor.GetProperty("alias").GetString());
        Assert.Equal("1002", monitor.GetProperty("edidSerial").GetString());
        Assert.Equal("Q27G2G4", monitor.GetProperty("model").GetString());
        Assert.Equal(268u, monitor.GetProperty("uid").GetUInt32());
    }

    [Fact]
    public void DoctorJsonSeparatesErrorsAndWarnings()
    {
        var config = StatusConfig();
        config.Sources.Add("Console");
        config.FindByAlias("TopLeft")!.Inputs.Add(new InputMapping { Value = 16, Label = "Console" });
        config.Monitors.Add(new MonitorConfig
        {
            Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
            Inputs = { new InputMapping { Value = 15, Label = "Home" } }
        });

        var output = Capture(json: true, () =>
            Assert.Equal(
                ExitCode.Ok,
                DoctorCommand.Run(JsonArgs("doctor"), ContextFor(FakeHardware.ThreeMonitorRig(), config))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Empty(json.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Contains(
            json.RootElement.GetProperty("warnings").EnumerateArray(),
            warning => warning.GetString()!.Contains("Console", StringComparison.Ordinal));
    }

    [Fact]
    public void JsonStdoutStaysParseableWhenStatusEmitsWarnings()
    {
        var config = StatusConfig();
        config.Monitors.Add(new MonitorConfig
        {
            Alias = "Detached", EdidSerial = "not-connected", Model = "Missing", Uid = 1
        });

        var output = Capture(json: true, () =>
            Assert.Equal(
                ExitCode.Ok,
                StatusCommand.Run(JsonArgs("status"), ContextFor(FakeHardware.ThreeMonitorRig(), config))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.False(output.Stdout.Contains("Detached", StringComparison.Ordinal));
        Assert.Contains("Detached", output.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigExceptionUnderJsonProducesAParseableErrorAndExitCodeTwo()
    {
        var output = Capture(json: false, () =>
            Assert.Equal(
                2,
                Program.Run(
                    ["list", "--json"],
                    _ => throw new ConfigException("config is not valid"))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal("config is not valid", json.RootElement.GetProperty("error").GetString());
        Assert.Contains("error: config is not valid", output.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void SetupExceptionUnderJsonProducesOneParseableErrorAndExitCodeTwo()
    {
        var output = Capture(json: false, () =>
            Assert.Equal(
                2,
                Program.Run(
                    ["setup", "--json"],
                    _ => throw new DdcMux.Core.Setup.SetupException("setup invariant failed"))));

        var documentText = Assert.Single(
            output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var json = JsonDocument.Parse(documentText);
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal("setup invariant failed", json.RootElement.GetProperty("error").GetString());
        Assert.Contains("error: setup invariant failed", output.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitJsonHelpAndUnknownCommandEmitOnlyAParseableErrorDocument()
    {
        var unknown = CaptureProgram(() =>
            Assert.Equal(2, Program.Main(["unknown", "--json"])));
        var help = CaptureProgram(() =>
            Assert.Equal(2, Program.Main(["list", "--help", "--json"])));

        AssertJsonError(unknown.Stdout, "Unknown command 'unknown'.");
        AssertJsonError(help.Stdout, "Help output is not available with --json.");
        Assert.DoesNotContain("Usage:", unknown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("error: Unknown command 'unknown'.", unknown.Stderr, StringComparison.Ordinal);
        Assert.Contains("error: Help output is not available with --json.", help.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void NoArgumentJsonRunsTheDefaultCycleAgainstTheInjectedHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var output = CaptureProgram(() =>
            Assert.Equal(0, Program.Run(["--json"], () => ContextFor(hardware, SwitchConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Single(json.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("", output.Stderr);
        Assert.Equal(1, hardware.WriteCalls);
    }

    [Fact]
    public void BareJsonWithNoProfileEmitsOneErrorDocumentAndNeverTouchesHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var contextFactoryObservedHardwareLock = false;

        var output = CaptureProgram(() =>
            Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(
                    ["--json"],
                    () =>
                    {
                        var probeAcquired = false;
                        var probe = new Thread(() =>
                        {
                            probeAcquired = HardwareLock.TryAcquire(
                                TimeSpan.Zero,
                                out var probeLock);
                            probeLock?.Dispose();
                        });
                        probe.Start();
                        Assert.True(probe.Join(TimeSpan.FromSeconds(2)));
                        contextFactoryObservedHardwareLock = !probeAcquired;

                        return ContextFor(hardware, new DdcMuxConfig());
                    })));

        var documents = output.Stdout
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var document = Assert.Single(documents);
        using var json = JsonDocument.Parse(document);
        Assert.Equal(
            (int)ExitCode.ConfigError,
            json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains(
            "No monitor profile found",
            json.RootElement.GetProperty("error").GetString(),
            StringComparison.Ordinal);
        Assert.Contains("error: No monitor profile found", output.Stderr, StringComparison.Ordinal);
        Assert.True(
            contextFactoryObservedHardwareLock,
            "profile loading must occur only after the command owns the hardware mutex");
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void ProgramRunResetsJsonModeBeforeTheNextHumanDiagnostic()
    {
        var originalConsole = AnsiConsole.Console;
        try
        {
            AnsiConsole.Record();
            var output = CaptureProgram(() =>
            {
                Assert.Equal(2, Program.Main(["unknown", "--json"]));
                Assert.Equal(
                    0,
                    Program.Run(
                        ["list"],
                        _ =>
                        {
                            Reporter.WriteWarning("human diagnostic");
                            return ExitCode.Ok;
                        }));
            });

            AssertJsonError(output.Stdout, "Unknown command 'unknown'.");
            Assert.Contains("error: Unknown command 'unknown'.", output.Stderr, StringComparison.Ordinal);
            Assert.Contains("warning: human diagnostic", AnsiConsole.ExportText(), StringComparison.Ordinal);
        }
        finally
        {
            Reporter.UseJson = false;
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void NonJsonSwitchOutputRemainsHumanReadable()
    {
        var originalConsole = AnsiConsole.Console;
        try
        {
            AnsiConsole.Record();
            Reporter.UseJson = false;

            Assert.Equal(
                ExitCode.Ok,
                SwitchCommand.Run(
                    new ParsedArgs("switch", ["Work"], false, false, false),
                    ContextFor(FakeHardware.ThreeMonitorRig(), SwitchConfig())));

            Assert.Contains("Monitor", AnsiConsole.ExportText());
        }
        finally
        {
            Reporter.UseJson = false;
            AnsiConsole.Console = originalConsole;
        }
    }

    [Theory]
    [MemberData(nameof(JsonEarlyCommandErrorCases))]
    public void JsonCommandEarlyErrorsEmitOneParseableErrorDocument(
        string expectedError,
        ExitCode expectedExit,
        Func<ExitCode> run)
    {
        var output = Capture(json: true, () => Assert.Equal(expectedExit, run()));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal(expectedError, json.RootElement.GetProperty("error").GetString());
        Assert.Equal((int)expectedExit, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains(expectedError, output.Stderr, StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> JsonEarlyCommandErrorCases()
    {
        const string busy = "Another ddcmux instance is using the monitors. Try again in a moment.";
        yield return
        [
            "Usage: ddcmux switch <source>",
            ExitCode.ConfigError,
            (Func<ExitCode>)(() => SwitchCommand.Run(JsonArgs("switch"), ContextFor(FakeHardware.ThreeMonitorRig(), SwitchConfig())))
        ];
        yield return
        [
            "Usage: ddcmux reconcile [source]",
            ExitCode.ConfigError,
            (Func<ExitCode>)(() => ReconcileCommand.Run(JsonArgs("reconcile", "Home", "Work"), ContextFor(FakeHardware.ThreeMonitorRig(), StatusConfig())))
        ];
        yield return
        [
            "No monitors detected.",
            ExitCode.NoHardware,
            (Func<ExitCode>)(() => ListCommand.Run(JsonArgs("list"), ContextFor(new FakeHardware(), StatusConfig())))
        ];
        yield return
        [
            "No monitors detected.",
            ExitCode.NoHardware,
            (Func<ExitCode>)(() => StatusCommand.Run(JsonArgs("status"), ContextFor(new FakeHardware(), StatusConfig())))
        ];
        yield return
        [
            "VCP code '0x10' is not valid. Expected one or two hexadecimal digits with no prefix, for example '60' (input select), '10' (brightness) or 'D6' (power mode).",
            ExitCode.ConfigError,
            (Func<ExitCode>)(() => RawCommand.RunGet(JsonArgs("get", "TopLeft", "0x10"), ContextFor(FakeHardware.ThreeMonitorRig(), StatusConfig())))
        ];
        yield return
        [
            "VCP 10 could not be read from Q27G2G4 [serial 1002] on \\\\.\\DISPLAY17.",
            ExitCode.Partial,
            (Func<ExitCode>)(() =>
            {
                var hardware = FakeHardware.ThreeMonitorRig();
                hardware.PanelBySerial("1002").ReadsToFail = 1;
                return RawCommand.RunGet(JsonArgs("get", "TopLeft", "10"), ContextFor(hardware, StatusConfig()));
            })
        ];
        yield return
        [
            busy,
            ExitCode.Partial,
            (Func<ExitCode>)RunBusyDoctorJson
        ];
    }

    [Fact]
    public void CommandFailuresRetainHumanReporterOutsideJson()
    {
        var originalConsole = AnsiConsole.Console;
        try
        {
            AnsiConsole.Record();
            Reporter.UseJson = false;

            Assert.Equal(
                ExitCode.ConfigError,
                SwitchCommand.Run(
                    new ParsedArgs("switch", [], false, false, false),
                    ContextFor(FakeHardware.ThreeMonitorRig(), SwitchConfig())));

            Assert.Contains("Usage: ddcmux switch <source>", AnsiConsole.ExportText(), StringComparison.Ordinal);
        }
        finally
        {
            Reporter.UseJson = false;
            AnsiConsole.Console = originalConsole;
        }
    }

    private static ParsedArgs JsonArgs(string command, params string[] operands) =>
        new(command, operands, NoVerify: false, Json: true, Help: false);

    private static string JsonEncoded(string value) => JsonSerializer.Serialize(value)[1..^1];

    private static CommandContext ContextFor(FakeHardware hardware, DdcMuxConfig config) => new(
        config,
        Path.Combine(Path.GetTempPath(), "ddcmux-json-test-" + Guid.NewGuid().ToString("N") + ".json"),
        hardware);

    private static DdcMuxConfig SwitchConfig() => new()
    {
        Sources = { "Work" },
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new InputMapping { Value = 18, Label = "Work" } }
            }
        }
    };

    private static DdcMuxConfig StatusConfig() => new()
    {
        Sources = { "Home" },
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new InputMapping { Value = 17, Label = "Home" } }
            }
        }
    };

    private static CapturedOutput Capture(bool json, Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Reporter.UseJson = json;
            action();
            return new CapturedOutput(stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static CapturedOutput CaptureProgram(Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            action();
            return new CapturedOutput(stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static void AssertJsonError(string output, string expectedError)
    {
        using var json = JsonDocument.Parse(output);
        Assert.Equal(expectedError, json.RootElement.GetProperty("error").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
    }

    private sealed record CapturedOutput(string Stdout, string Stderr);

    private sealed class FalseReturningWriteHardware(IMonitorHardware inner) : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();
        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);
        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);
        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) => inner.GetCapabilitiesString(monitor);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            inner.Write(monitor, code, value);
            return false;
        }
    }

    private static ExitCode RunBusyDoctorJson()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var handle));
            using (handle)
            {
                acquired.Set();
                release.Wait();
            }
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));

        try
        {
            return DoctorCommand.Run(
                JsonArgs("doctor"),
                ContextFor(FakeHardware.ThreeMonitorRig(), StatusConfig()));
        }
        finally
        {
            release.Set();
            owner.Join();
        }
    }
}
