using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class SettingsCommandTests
{
    [Fact]
    public void InspectReadsTheCuratedCatalogInOneBatchForTheExplicitAlias()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeInspectable(hardware);

        var result = Run(Args("inspect", "TopLeft"), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Contains("TopLeft", result.Stdout);
        Assert.Contains("brightness", result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public void InspectAllReadsOneSequentialBatchPerPresentConfiguredMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeInspectable(hardware);

        var result = Run(ArgsWith(all: true, operands: ["inspect"]), hardware, ThreeMonitorConfig());

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(3, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.ParallelReadManyCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Contains("TopLeft", result.Stdout);
        Assert.Contains("TopRight", result.Stdout);
        Assert.Contains("Main", result.Stdout);
    }

    [Theory]
    [InlineData(true, false, "Inspection does not accept")]
    [InlineData(false, true, "Inspection does not accept")]
    [InlineData(true, true, "cannot be combined")]
    public void InspectRejectsVerificationFlagsBeforeCreatingAContext(
        bool noVerify,
        bool verify,
        string expected)
    {
        var created = false;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            ArgsWith(noVerify: noVerify, verify: verify, operands: ["inspect", "TopLeft"]),
            stdout,
            stderr,
            () =>
            {
                created = true;
                throw new InvalidOperationException("Context must not be created.");
            });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(created);
        Assert.Contains(expected, stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(InvalidGrammar))]
    public void MissingExtraAndAmbiguousOperandsAreRejectedBeforeHardware(
        string[] operands,
        bool all)
    {
        var created = false;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            ArgsWith(all: all, operands: operands),
            stdout,
            stderr,
            () =>
            {
                created = true;
                throw new InvalidOperationException("Context must not be created.");
            });

        Assert.Equal((int)ExitCode.ConfigError, exit);
        Assert.False(created);
        Assert.Contains("ddcmux settings", stderr.ToString());
    }

    public static TheoryData<string[], bool> InvalidGrammar => new()
    {
        { Array.Empty<string>(), false },
        { new[] { "inspect" }, false },
        { new[] { "inspect", "TopLeft", "extra" }, false },
        { new[] { "inspect", "TopLeft" }, true },
        { new[] { "adjust", "TopLeft", "brightness" }, false },
        { new[] { "adjust", "TopLeft", "brightness", "10", "extra" }, false },
        { new[] { "adjust", "TopLeft", "brightness", "10" }, true },
        { new[] { "cycle", "TopLeft", "brightness", "10" }, false },
        { new[] { "cycle", "brightness", "10" }, true },
        { new[] { "frobnicate", "TopLeft" }, false }
    };

    [Theory]
    [InlineData("16")]
    [InlineData("0x10")]
    [InlineData("luminance")]
    public void AdjustRejectsNumericAndUnknownSettingNamesBeforeHardware(string setting)
    {
        var result = RunWithoutContext(Args("adjust", "TopLeft", setting, "10"));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Unknown managed setting name", result.Stderr);
    }

    [Fact]
    public void AdjustRejectsReadOnlyCatalogEntriesBeforeHardware()
    {
        var result = RunWithoutContext(Args("adjust", "TopLeft", "contrast", "10"));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("not enabled for managed adjustment", result.Stderr);
    }

    [Theory]
    [InlineData("0x10")]
    [InlineData("10.0")]
    [InlineData(" 10")]
    [InlineData("10 ")]
    public void AdjustAcceptsOnlySignedBaseTenDeltaSyntax(string delta)
    {
        var result = RunWithoutContext(Args("adjust", "TopLeft", "brightness", delta));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("signed base-10", result.Stderr);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+10")]
    [InlineData("0x10")]
    [InlineData("10.0")]
    public void CycleAcceptsOnlyUnsignedBaseTenValueSyntax(string value)
    {
        var result = RunWithoutContext(Args("cycle", "TopLeft", "brightness", "0", value));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("unsigned base-10", result.Stderr);
    }

    [Fact]
    public void CycleRejectsDuplicateValuesBeforeHardware()
    {
        var result = RunWithoutContext(
            Args("cycle", "TopLeft", "brightness", "0", "50", "50"));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("unique", result.Stderr);
    }

    [Fact]
    public void AdjustExplicitAliasUsesSignedDeltaAndVerifiedExecutionByDefault()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(Args("adjust", "TopLeft", "brightness", "-10"), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(80u, hardware.PanelBySerial("1002").Values[VcpCode.Brightness]);
        var write = Assert.Single(hardware.WriteLog);
        Assert.Equal(VcpCode.Brightness, write.Code);
        Assert.Equal(80u, write.Value);
        Assert.True(hardware.ReadCalls > 1, "default verification must perform read-back");
        Assert.Contains("Applied", result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public void AdjustNoVerifyPerformsOnlyTheSinglePrerequisiteRead()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(
            ArgsWith(noVerify: true, operands: ["adjust", "TopLeft", "brightness", "+5"]),
            hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(95u, hardware.PanelBySerial("1002").Values[VcpCode.Brightness]);
        Assert.Equal(1, hardware.ReadCalls);
        Assert.Single(hardware.WriteLog);
        Assert.Contains("not verified", result.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CycleAllUsesCallerOrderAndWritesEveryConfiguredTargetSequentially()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(
            ArgsWith(
                all: true,
                noVerify: true,
                operands: ["cycle", "brightness", "12", "90"]),
            hardware,
            ThreeMonitorConfig());

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(12u, hardware.PanelBySerial("1002").Values[VcpCode.Brightness]);
        Assert.Equal(12u, hardware.PanelBySerial("1001").Values[VcpCode.Brightness]);
        Assert.Equal(90u, hardware.PanelBySerial("DEMO000001").Values[VcpCode.Brightness]);
        Assert.Equal(3, hardware.ReadCalls);
        Assert.Equal(3, hardware.WriteCalls);
        Assert.Equal(
            [@"\\.\DISPLAY17", @"\\.\DISPLAY18", @"\\.\DISPLAY19"],
            hardware.WriteLog.Select(write => write.GdiName));
    }

    [Fact]
    public void ExplicitUnknownAliasIsAConfigurationErrorAndNeverWrites()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(Args("adjust", "Unknown", "brightness", "5"), hardware);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Unknown configured monitor alias 'Unknown'", result.Stderr);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void NoDetectedTargetHardwareReturnsExitThreeWithoutReadsOrWrites()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").Absent = true;

        var result = Run(Args("inspect", "TopLeft"), hardware);

        Assert.Equal((int)ExitCode.NoHardware, result.Exit);
        Assert.Contains("No target monitors detected", result.Stderr);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void JsonInspectUsesFriendlySettingsAndOneDocument()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeInspectable(hardware);

        var result = Run(ArgsWith(json: true, operands: ["inspect", "TopLeft"]), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        using var json = JsonDocument.Parse(result.Stdout);
        var monitor = Assert.Single(json.RootElement.GetProperty("monitors").EnumerateArray());
        Assert.Equal("TopLeft", monitor.GetProperty("alias").GetString());
        Assert.Contains(
            monitor.GetProperty("settings").EnumerateArray(),
            setting => setting.GetProperty("name").GetString() == "brightness" &&
                       setting.GetProperty("writeEnabled").GetBoolean());
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public void JsonCatalogErrorWritesOneErrorDocumentAndDiagnosticToStderr()
    {
        var result = RunWithoutContext(
            ArgsWith(json: true, operands: ["adjust", "TopLeft", "16", "5"]));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        using var json = JsonDocument.Parse(result.Stdout);
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("Unknown managed setting name", json.RootElement.GetProperty("error").GetString());
        Assert.Contains("Unknown managed setting name", result.Stderr);
    }

    [Fact]
    public void OutputFormattingRunsAfterTheHardwareLockIsReleased()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeInspectable(hardware);
        var stdout = new LockCheckingWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            Args("inspect", "TopLeft"),
            stdout,
            stderr,
            () => ContextFor(hardware));

        Assert.Equal((int)ExitCode.Ok, exit);
        Assert.True(stdout.LockWasAvailableOnFirstWrite);
    }

    [Theory]
    [InlineData("adjust")]
    [InlineData("cycle")]
    public void MutationsRejectBothVerificationFlagsBeforeCreatingAContext(string operation)
    {
        var operands = operation == "adjust"
            ? new[] { operation, "TopLeft", "brightness", "5" }
            : new[] { operation, "TopLeft", "brightness", "0", "50" };
        var result = RunWithoutContext(ArgsWith(
            noVerify: true,
            verify: true,
            operands: operands));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("cannot be combined", result.Stderr);
    }

    [Fact]
    public void ProgramDispatchesSettingsWithoutLaunchingFirstRunSetup()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        MakeInspectable(hardware);
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var exit = Program.Run(
                ["settings", "inspect", "TopLeft"],
                () => ContextFor(hardware));

            Assert.Equal((int)ExitCode.Ok, exit);
            Assert.Contains("brightness", stdout.ToString());
            Assert.Equal(string.Empty, stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void AllMutationPrerequisiteReadsFinishBeforeTheFirstSequentialWrite()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new SequencedHardware(inner);
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            ArgsWith(
                all: true,
                noVerify: true,
                operands: ["adjust", "brightness", "5"]),
            stdout,
            stderr,
            () => new CommandContext(
                ThreeMonitorConfig(),
                Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
                hardware));

        Assert.Equal((int)ExitCode.Ok, exit);
        Assert.Equal(["read", "read", "read", "write", "write", "write"], hardware.Sequence);
    }

    [Fact]
    public void UnreadableInspectionReturnsTargetFailureWithoutLoggingAMutation()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var logPath = Path.Combine(Path.GetTempPath(), "ddcmux-settings-test-" + Guid.NewGuid() + ".log");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            Args("inspect", "TopLeft"),
            stdout,
            stderr,
            () => ContextFor(hardware),
            logPath);

        Assert.Equal((int)ExitCode.Partial, exit);
        Assert.False(File.Exists(logPath));
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void MutationFailureIsLoggedAfterTheReadOnlyPreflightRejectsTheWrite()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var logPath = Path.Combine(Path.GetTempPath(), "ddcmux-settings-test-" + Guid.NewGuid() + ".log");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = SettingsCommand.Run(
            Args("adjust", "TopLeft", "brightness", "5"),
            stdout,
            stderr,
            () => ContextFor(hardware),
            logPath);

        Assert.Equal((int)ExitCode.Partial, exit);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Contains("FAILED settings adjust brightness TopLeft VCP 10", File.ReadAllText(logPath));
    }

    [Fact]
    public void DuplicateConfiguredAliasesFailValidationBeforeHardwareEnumeration()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = OneMonitorConfig();
        config.Monitors.Add(new MonitorConfig
        {
            Alias = "TopLeft", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264
        });

        var result = Run(ArgsWith(all: true, operands: ["inspect"]), hardware, config);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("alias 'TopLeft' is used more than once", result.Stderr);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void JsonAdjustmentReportsTheFriendlySettingAndExplicitOutcome()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(
            ArgsWith(
                noVerify: true,
                json: true,
                operands: ["adjust", "TopLeft", "brightness", "5"]),
            hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        using var json = JsonDocument.Parse(result.Stdout);
        var row = Assert.Single(json.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("brightness", row.GetProperty("setting").GetString());
        Assert.Equal("10", row.GetProperty("vcp").GetString());
        Assert.Equal(90u, row.GetProperty("before").GetUInt32());
        Assert.Equal(95u, row.GetProperty("target").GetUInt32());
        Assert.Equal("Applied", row.GetProperty("outcome").GetString());
        Assert.Equal(string.Empty, result.Stderr);
    }

    private static ParsedArgs Args(params string[] operands) =>
        ArgsWith(operands: operands);

    private static ParsedArgs ArgsWith(
        bool all = false,
        bool noVerify = false,
        bool verify = false,
        bool json = false,
        params string[] operands) =>
        new("settings", operands, noVerify, json, Help: false, verify, all);

    private static Captured Run(
        ParsedArgs args,
        FakeHardware hardware,
        DdcMuxConfig? config = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SettingsCommand.Run(
            args,
            stdout,
            stderr,
            () => ContextFor(hardware, config ?? OneMonitorConfig()));
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static Captured RunWithoutContext(ParsedArgs args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SettingsCommand.Run(
            args,
            stdout,
            stderr,
            () => throw new InvalidOperationException("Static validation must precede context creation."));
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static CommandContext ContextFor(FakeHardware hardware, DdcMuxConfig? config = null) => new(
        config ?? OneMonitorConfig(),
        Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
        hardware);

    private static DdcMuxConfig OneMonitorConfig() => new()
    {
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft",
                EdidSerial = "1002",
                Model = "Q27G2G4",
                Uid = 268
            }
        }
    };

    private static DdcMuxConfig ThreeMonitorConfig() => new()
    {
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268
            },
            new MonitorConfig
            {
                Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264
            },
            new MonitorConfig
            {
                Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256
            }
        }
    };

    private static void MakeInspectable(FakeHardware hardware)
    {
        foreach (var serial in new[] { "1002", "1001", "DEMO000001" })
        {
            var panel = hardware.PanelBySerial(serial);
            foreach (var setting in VcpSettingCatalog.All.Where(setting =>
                         setting.AllowedOperations.Contains(ManagedVcpOperation.Inspect)))
            {
                panel.Values.TryAdd(setting.Code, 50);
            }
        }
    }

    private sealed record Captured(int Exit, string Stdout, string Stderr);

    private sealed class LockCheckingWriter : StringWriter
    {
        public bool LockWasAvailableOnFirstWrite { get; private set; }

        public override void WriteLine(string? value)
        {
            CheckLockOnce();
            base.WriteLine(value);
        }

        private void CheckLockOnce()
        {
            if (GetStringBuilder().Length > 0) return;

            var available = false;
            var thread = new Thread(() =>
            {
                available = HardwareLock.TryAcquire(TimeSpan.Zero, out var handle);
                handle?.Dispose();
            });
            thread.Start();
            thread.Join();
            LockWasAvailableOnFirstWrite = available;
        }
    }

    private sealed class SequencedHardware(FakeHardware inner) : IMonitorHardware
    {
        public List<string> Sequence { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            Sequence.Add("read");
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(
            MonitorRef monitor,
            IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Sequence.Add("write");
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
