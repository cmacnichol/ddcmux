using System.Text.Json;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

public sealed class IdentifyCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddcmux-identify-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void UsesDefaultDurationAndWritesHumanOutputOnlyAfterSessionsDispose()
    {
        var identifier = new FakeIdentifier();
        var delay = new RecordingDelay(identifier);
        var output = new DisposalCheckingWriter(identifier);
        var exit = IdentifyCommand.Run(
            Args("TopLeft"), output, TextWriter.Null,
            () => Context(FakeHardware.ThreeMonitorRig()), _ => identifier, delay, CancellationToken.None);

        Assert.Equal((int)ExitCode.Ok, exit);
        Assert.Equal([TimeSpan.FromSeconds(3)], delay.Durations);
        Assert.Equal(0, identifier.Active);
        Assert.Contains("TopLeft", output.ToString());
        Assert.Contains("Displayed", output.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public void RejectsOutOfRangeDurationBeforeCreatingAContext(int seconds)
    {
        var result = RunWithoutContext(Args("TopLeft", seconds));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("between 1 and 30", result.Stderr);
    }

    [Fact]
    public void ResolvesConfiguredAliasWithoutWritingConfiguration()
    {
        var configPath = Path.Combine(_directory, "config.json");
        var result = Run(Args("TopRight"), FakeHardware.ThreeMonitorRig(), new FakeIdentifier(), new RecordingDelay(), configPath);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Contains("TopRight", result.Stdout);
        Assert.False(File.Exists(configPath));
    }

    [Fact]
    public void ResolvesConnectedSerialBeforeSetup()
    {
        var result = Run(
            Args("DEMO000001"),
            FakeHardware.ThreeMonitorRig(),
            new FakeIdentifier(),
            new RecordingDelay(),
            config: new DdcMuxConfig());

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Contains("DEMO000001", result.Stdout);
    }

    [Fact]
    public void AllIdentifiesEachConnectedMonitorAndEmitsJsonOnlyAfterDisposal()
    {
        var identifier = new FakeIdentifier();
        var result = Run(Args(all: true, json: true), FakeHardware.ThreeMonitorRig(), identifier, new RecordingDelay(identifier));

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(0, identifier.Active);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.False(document.RootElement.GetProperty("anyFailed").GetBoolean());
        Assert.Equal(3, document.RootElement.GetProperty("results").GetArrayLength());
        Assert.Equal("Overlay", document.RootElement.GetProperty("results")[0].GetProperty("method").GetString());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void RejectsVerificationFlagsBeforeCreatingAContext(bool verify, bool noVerify)
    {
        var result = RunWithoutContext(Args("TopLeft", verify: verify, noVerify: noVerify));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("does not accept --verify or --no-verify", result.Stderr);
    }

    [Fact]
    public void AnyFailedIdentificationReturnsPartial()
    {
        var result = Run(Args("TopLeft"), FakeHardware.ThreeMonitorRig(),
            new FakeIdentifier(IdentificationMethod.Unavailable, "No marker"), new RecordingDelay());

        Assert.Equal((int)ExitCode.Partial, result.Exit);
        Assert.Contains("Failed", result.Stdout);
    }

    [Fact]
    public void CancellationRestoresTheActiveSessionBeforePropagating()
    {
        var identifier = new FakeIdentifier(IdentificationMethod.BrightnessFallback);
        using var cancellation = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => IdentifyCommand.Run(
            Args("TopLeft"), TextWriter.Null, TextWriter.Null,
            () => Context(FakeHardware.ThreeMonitorRig()),
            _ => identifier,
            new CancellingDelay(cancellation),
            cancellation.Token));

        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void ConcreteFactoryDoesNotLockHardwareForAnOverlayIdentification()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var monitor = new SetupMonitor(
            panel.Identity, panel.GdiName, panel.Bounds, panel.Primary, [], null);
        var overlayShown = false;

        using var session = IdentifyCommand.CreateStandaloneIdentifier(
            hardware,
            (_, _) =>
            {
                overlayShown = true;
                return new NoOpHandle();
            })
            .Identify(monitor, ordinal: 1, total: 1);

        Assert.True(overlayShown);
        Assert.True(CanAcquireHardwareLockFromAnotherThread());
    }

    [Fact]
    public void ConcreteFactoryLocksOnlyTheBrightnessFallback()
    {
        var hardware = new FakeHardware();
        var panel = new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("SERIAL", "Panel", 1),
            GdiName = @"\\.\DISPLAY1",
            Bounds = null
        };
        panel.Values[VcpCode.Brightness] = 90;
        hardware.Add(panel);
        var monitor = new SetupMonitor(
            panel.Identity, panel.GdiName, panel.Bounds, panel.Primary, [], null);

        using (IdentifyCommand.CreateStandaloneIdentifier(
                   hardware,
                   (_, _) => throw new InvalidOperationException("Overlay must not be called without bounds."))
               .Identify(monitor, ordinal: 1, total: 1))
        {
            Assert.False(CanAcquireHardwareLockFromAnotherThread());
        }

        Assert.True(CanAcquireHardwareLockFromAnotherThread());
        Assert.Equal(90u, panel.Values[VcpCode.Brightness]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private Captured Run(
        ParsedArgs args,
        IMonitorHardware hardware,
        IMonitorIdentifier identifier,
        IIdentificationDelay delay,
        string? configPath = null,
        DdcMuxConfig? config = null)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = IdentifyCommand.Run(args, stdout, stderr,
            () => Context(hardware, configPath, config), _ => identifier, delay, CancellationToken.None);
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static Captured RunWithoutContext(ParsedArgs args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = IdentifyCommand.Run(args, stdout, stderr,
            () => throw new InvalidOperationException("Validation must precede context creation."),
            _ => throw new InvalidOperationException("Validation must precede identifier construction."),
            new RecordingDelay(), CancellationToken.None);
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static ParsedArgs Args(
        string? target = null,
        int? seconds = null,
        bool all = false,
        bool verify = false,
        bool noVerify = false,
        bool json = false) =>
        new("identify", target is null ? [] : [target], noVerify, json, Help: false, verify, all, Seconds: seconds);

    private static CommandContext Context(
        IMonitorHardware hardware,
        string? configPath = null,
        DdcMuxConfig? config = null) => new(
        config ?? new DdcMuxConfig
        {
            Monitors =
            [
                new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4" },
                new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4" },
                new MonitorConfig { Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC" }
            ]
        },
        configPath ?? Path.Combine(Path.GetTempPath(), "ddcmux-identify-config-" + Guid.NewGuid().ToString("N") + ".json"),
        hardware);

    private static bool CanAcquireHardwareLockFromAnotherThread()
    {
        var acquired = false;
        var thread = new Thread(() =>
        {
            acquired = HardwareLock.TryAcquire(TimeSpan.FromMilliseconds(100), out var hardwareLock);
            hardwareLock?.Dispose();
        });

        thread.Start();
        thread.Join();
        return acquired;
    }

    private sealed class RecordingDelay(FakeIdentifier? identifier = null) : IIdentificationDelay
    {
        public List<TimeSpan> Durations { get; } = [];

        public void Wait(TimeSpan duration, CancellationToken cancellationToken)
        {
            Assert.True(identifier is null || identifier.Active == 1);
            Durations.Add(duration);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed class CancellingDelay(CancellationTokenSource cancellation) : IIdentificationDelay
    {
        public void Wait(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed class DisposalCheckingWriter(FakeIdentifier identifier) : StringWriter
    {
        public override void Write(string? value)
        {
            Assert.Equal(0, identifier.Active);
            base.Write(value);
        }

        public override void WriteLine(string? value)
        {
            Assert.Equal(0, identifier.Active);
            base.WriteLine(value);
        }
    }

    private sealed class NoOpHandle : IDisposable
    {
        public void Dispose() { }
    }

    private sealed record Captured(int Exit, string Stdout, string Stderr);
}
