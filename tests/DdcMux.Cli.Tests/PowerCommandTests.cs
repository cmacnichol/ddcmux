using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class PowerCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "ddcmux-power-command-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void OffTargetsOneConfiguredMonitorAndDescribesTheAcknowledgement()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(Args(operands: ["off", "TopLeft"]), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        var write = Assert.Single(hardware.WriteLog);
        Assert.Equal(0xD6, write.Code);
        Assert.Equal(4u, write.Value);
        Assert.Contains("AcknowledgedUnverifiable", result.Stdout);
        Assert.Contains("acknowledged", result.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AllTargetsEveryConfiguredMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(Args(all: true, operands: ["off"]), hardware);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(3, hardware.WriteLog.Count);
        Assert.All(hardware.WriteLog, write =>
        {
            Assert.Equal(0xD6, write.Code);
            Assert.Equal(4u, write.Value);
        });
    }

    [Theory]
    [InlineData()]
    [InlineData("off")]
    [InlineData("hard", "TopLeft")]
    [InlineData("hard-off", "TopLeft")]
    [InlineData("5", "TopLeft")]
    [InlineData("off", "TopLeft", "--value", "5")]
    [InlineData("off", "TopLeft", "extra")]
    public void HardOffAndNumericManagedPowerGrammarIsRejectedBeforeContextCreation(params string[] operands)
    {
        var result = RunWithoutContext(Args(operands: operands));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Usage:", result.Stderr);
    }

    [Fact]
    public void UnknownAliasIsAConfigurationErrorWithoutWrites()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(Args(operands: ["off", "Missing"]), hardware);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Unknown configured monitor alias 'Missing'", result.Stderr);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OffRejectsEveryVerificationFlagBeforeContextCreation(bool noVerify)
    {
        var result = RunWithoutContext(Args(noVerify: noVerify, verify: !noVerify, operands: ["off", "TopLeft"]));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("does not accept --verify or --no-verify", result.Stderr);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("toggle")]
    public void OnAndToggleRejectConflictingVerificationFlagsBeforeContextCreation(string action)
    {
        var result = RunWithoutContext(Args(noVerify: true, verify: true, operands: [action, "TopLeft"]));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("cannot be combined", result.Stderr);
    }

    [Fact]
    public void NoLiveTargetHardwareMapsToExitThree()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").Absent = true;

        var result = Run(Args(operands: ["off", "TopLeft"]), hardware);

        Assert.Equal((int)ExitCode.NoHardware, result.Exit);
        Assert.Contains("No target monitors detected", result.Stderr);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void FailedPowerWritesAreRecordedButAcknowledgedOffIsNot()
    {
        var hardware = new RejectingHardware(FakeHardware.ThreeMonitorRig());
        var failedLog = Path.Combine(_directory, "failed.log");
        var successfulLog = Path.Combine(_directory, "success.log");

        var failed = Run(Args(operands: ["off", "TopLeft"]), hardware, failedLog);

        Assert.Equal((int)ExitCode.Partial, failed.Exit);
        Assert.Contains("FAILED power off", File.ReadAllText(failedLog));

        var success = Run(Args(operands: ["off", "TopLeft"]), FakeHardware.ThreeMonitorRig(), successfulLog);

        Assert.Equal((int)ExitCode.Ok, success.Exit);
        Assert.False(File.Exists(successfulLog));
    }

    [Fact]
    public void JsonOutputUsesThePowerContract()
    {
        var result = Run(Args(json: true, operands: ["off", "TopLeft"]), FakeHardware.ThreeMonitorRig());

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.Equal("off", document.RootElement.GetProperty("action").GetString());
        Assert.Equal("AcknowledgedUnverifiable", document.RootElement
            .GetProperty("results")[0].GetProperty("outcome").GetString());
    }

    [Fact]
    public void ProgramRoutesPowerThroughTheInputOnlyContextFactory()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshotCreated = false;
        var settingsCreated = false;
        var context = new CommandContext(Config(), Path.Combine(_directory, "config.json"), hardware);

        var exit = Program.Run(
            ["power", "off", "TopLeft"],
            () => context,
            () => context,
            () =>
            {
                settingsCreated = true;
                throw new InvalidOperationException("Power must use the input-only context.");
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

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private Captured Run(
        ParsedArgs args,
        IMonitorHardware hardware,
        string? failureLogPath = null)
    {
        Directory.CreateDirectory(_directory);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = PowerCommand.Run(
            args,
            stdout,
            stderr,
            () => new CommandContext(Config(), Path.Combine(_directory, "config.json"), hardware),
            failureLogPath);
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static Captured RunWithoutContext(ParsedArgs args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = PowerCommand.Run(
            args,
            stdout,
            stderr,
            () => throw new InvalidOperationException("Validation must precede context creation."));
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static ParsedArgs Args(
        bool all = false,
        bool noVerify = false,
        bool verify = false,
        bool json = false,
        params string[] operands) =>
        new("power", operands, noVerify, json, Help: false, verify, all);

    private static DdcMuxConfig Config() => new()
    {
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268 },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264 },
            new MonitorConfig { Alias = "Ultrawide", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256 }
        }
    };

    private sealed record Captured(int Exit, string Stdout, string Stderr);

    private sealed class RejectingHardware(IMonitorHardware inner) : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();
        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);
        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);
        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) => inner.GetCapabilitiesString(monitor);
        public bool Write(MonitorRef monitor, byte code, uint value) => false;
    }
}
