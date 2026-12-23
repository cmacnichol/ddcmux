using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class SettingsSnapshotCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "ddcmux-settings-snapshot-command-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExportReadsTheSelectedMonitorPublishesSnapshotAndNeverWritesHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeSnapshotReadable(hardware);
        var path = Path.Combine(_directory, "nested", "snapshot.json");

        var result = Run(Args("export", "TopLeft", path), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.True(File.Exists(path));
        Assert.True(hardware.ReadManyCalls > 0);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Contains("TopLeft", result.Stdout);
    }

    [Theory]
    [InlineData("export")]
    [InlineData("diff")]
    public void ExportAndDiffRejectVerificationFlagsBeforeContextCreation(string operation)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            ArgsWith(noVerify: true, operands: [operation, "TopLeft", "snapshot.json"]),
            stdout,
            stderr,
            () => throw new InvalidOperationException("Context must not be created."));

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.Contains("does not accept --verify or --no-verify", stderr.ToString());
    }

    [Fact]
    public void IncludeInputIsRejectedOutsideSnapshotImportBeforeContextCreation()
    {
        foreach (var operands in new[]
                 {
                     new[] { "inspect", "TopLeft" },
                     new[] { "profiles" },
                     new[] { "capture", "Desk", "TopLeft", "brightness" },
                     new[] { "apply", "Desk", "TopLeft" },
                     new[] { "delete", "Desk" }
                 })
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var exit = SettingsCommand.Run(
                ArgsWith(includeInput: true, operands: operands),
                stdout,
                stderr,
                () => throw new InvalidOperationException("Context must not be created."));

            Assert.Equal((int)ExitCode.ConfigError, exit);
            Assert.Contains("only accepted by settings import", stderr.ToString());
        }
    }

    [Fact]
    public void ProgramRoutesSnapshotOperationsToTheInputOnlySnapshotFactory()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = WriteSnapshot("1002");
        var snapshotCreated = false;
        var settingsCreated = false;
        var context = new CommandContext(
            new DdcMuxConfig { Monitors = [new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268
            }] },
            Path.Combine(_directory, "config.json"),
            hardware);

        var exit = Program.Run(
            ["settings", "diff", "TopLeft", path],
            () => context,
            () => context,
            () =>
            {
                settingsCreated = true;
                throw new InvalidOperationException("Full settings context must not be used.");
            },
            () =>
            {
                snapshotCreated = true;
                return context;
            });

        Assert.Equal((int)ExitCode.Ok, exit);
        Assert.True(snapshotCreated);
        Assert.False(settingsCreated);
    }

    [Fact]
    public void DiffValidatesTheEntireFileBeforeAnyHardwareRead()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = Path.Combine(_directory, "invalid.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, """
            {"schemaVersion":1,"exportedAtUtc":"2026-07-31T12:00:00Z","monitors":[{"alias":"TopLeft","edidSerial":"1002","model":"Q27G2G4","settings":[{"name":"unknown","vcp":"10","value":40,"maximum":100,"importPolicy":"Default"}]}]}
            """);

        var result = Run(Args("diff", "TopLeft", path), hardware);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void ImportRejectsSerialMismatchBeforeAnyWrite()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = WriteSnapshot("not-matching");

        var result = Run(ArgsWith(noVerify: true, operands: ["import", "TopLeft", path]), hardware);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Contains("serial scope", result.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImportExcludesInputUnlessExplicitlyIncluded()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = WriteSnapshot("1002", includeInput: true);

        var excluded = Run(ArgsWith(noVerify: true, operands: ["import", "TopLeft", path]), hardware);

        Assert.Equal((int)ExitCode.Ok, excluded.Exit);
        Assert.DoesNotContain(hardware.WriteLog, write => write.Code == VcpCode.InputSelect);

        var included = Run(ArgsWith(noVerify: true, includeInput: true, operands: ["import", "TopLeft", path]), hardware);

        Assert.Equal((int)ExitCode.Ok, included.Exit);
        Assert.Contains(hardware.WriteLog, write => write.Code == VcpCode.InputSelect);
    }

    [Fact]
    public void ImportAcceptsTheNormalVerifyFlag()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = WriteSnapshot("1002");

        var result = Run(ArgsWith(verify: true, operands: ["import", "TopLeft", path]), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Contains(hardware.WriteLog, write => write.Code == VcpCode.Brightness);
    }

    [Fact]
    public void DiffReadFailuresDoNotCreateFailureLogs()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var path = WriteSnapshot("1002");
        var logPath = Path.Combine(_directory, "diff.log");

        var result = Run(Args("diff", "TopLeft", path), hardware, logPath);

        Assert.Equal((int)ExitCode.Partial, result.Exit);
        Assert.False(File.Exists(logPath));
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void ImportFailuresAreTheOnlySnapshotFailuresRecordedInFailureLog()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var path = WriteSnapshot("1002");
        var logPath = Path.Combine(_directory, "import.log");

        var result = Run(
            ArgsWith(noVerify: true, operands: ["import", "TopLeft", path]),
            hardware,
            logPath);

        Assert.Equal((int)ExitCode.Partial, result.Exit);
        Assert.Contains("FAILED settings import", File.ReadAllText(logPath));
    }

    [Fact]
    public void DiffJsonWritesExactlyOneDocument()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var path = WriteSnapshot("1002");

        var result = Run(ArgsWith(json: true, operands: ["diff", "TopLeft", path]), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.True(document.RootElement.TryGetProperty("results", out _));
        Assert.DoesNotContain("Monitor\t", result.Stdout);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private string WriteSnapshot(string serial, bool includeInput = false)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".json");
        var settings = new List<SnapshotSetting>
        {
            new() { Name = "brightness", Vcp = "10", Value = 40, Maximum = 100 }
        };
        if (includeInput)
        {
            settings.Add(new SnapshotSetting
            {
                Name = "input-select", Vcp = "60", Value = 18, Maximum = 100,
                ImportPolicy = SnapshotImportPolicy.ExplicitInputOptIn
            });
        }

        SettingsSnapshotService.SaveAtomically(new SettingsSnapshot
        {
            ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:00:00Z"),
            Monitors = [new SnapshotMonitor
            {
                Alias = "Different", EdidSerial = serial, Model = "Different", Settings = settings
            }]
        }, path);
        return path;
    }

    private Captured Run(ParsedArgs args, FakeHardware hardware, string? failureLogPath = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SettingsCommand.Run(
            args,
            stdout,
            stderr,
            () => new CommandContext(
                new DdcMuxConfig { Monitors = [new MonitorConfig
                {
                    Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268
                }] },
                Path.Combine(_directory, "config.json"),
                hardware),
            failureLogPath);
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static ParsedArgs Args(params string[] operands) => ArgsWith(operands: operands);

    private static ParsedArgs ArgsWith(
        bool noVerify = false,
        bool verify = false,
        bool json = false,
        bool includeInput = false,
        params string[] operands) =>
        new("settings", operands, noVerify, json, Help: false, verify, All: false, includeInput);

    private static void MakeSnapshotReadable(FakeHardware hardware)
    {
        var panel = hardware.PanelBySerial("1002");
        foreach (var setting in VcpSettingCatalog.All.Where(setting =>
                     setting.AllowedOperations.Contains(ManagedVcpOperation.Snapshot)))
            panel.Values.TryAdd(setting.Code, 50);
    }

    private sealed record Captured(int Exit, string Stdout, string Stderr);
}
