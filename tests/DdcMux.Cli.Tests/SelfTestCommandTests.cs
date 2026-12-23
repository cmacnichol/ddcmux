using System.Text.Json;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class SelfTestCommandTests
{
    private static ParsedArgs Args(bool json = false, params string[] operands) =>
        new("selftest", operands, NoVerify: false, Json: json, Help: false);

    private static CommandContext Context(IMonitorHardware hardware, DdcMuxConfig? config = null) =>
        new(
            config ?? new DdcMuxConfig(),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
            hardware);

    [Fact]
    public void AHealthyRigExitsZero()
    {
        Assert.Equal(
            ExitCode.Ok,
            SelfTestCommand.Run(Args(), Context(FakeHardware.ThreeMonitorRig())));
    }

    [Fact]
    public void AFailingMonitorExitsPartial()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").CodesThatNeverTake.Add(VcpCode.Brightness);

        Assert.Equal(ExitCode.Partial, SelfTestCommand.Run(Args(), Context(hardware)));
    }

    [Fact]
    public void NoMonitorsExitsNoHardware()
    {
        Assert.Equal(
            ExitCode.NoHardware,
            SelfTestCommand.Run(Args(), Context(new FakeHardware())));
    }

    [Fact]
    public void JsonOutputIsExactlyOneSourceGeneratedDocumentWithoutSpectreOutput()
    {
        var originalConsole = AnsiConsole.Console;
        var originalOut = Console.Out;
        var originalJson = Reporter.UseJson;
        var buffer = new StringWriter();
        var spectreBuffer = new StringWriter();

        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Out = new AnsiConsoleOutput(spectreBuffer)
            });
            Console.SetOut(buffer);
            Reporter.UseJson = true;

            Assert.Equal(
                ExitCode.Ok,
                SelfTestCommand.Run(Args(json: true), Context(FakeHardware.ThreeMonitorRig())));

            var documentText = Assert.Single(
                buffer.ToString().Split(
                    Environment.NewLine,
                    StringSplitOptions.RemoveEmptyEntries));
            using var document = JsonDocument.Parse(documentText);
            Assert.False(document.RootElement.GetProperty("anyFailed").GetBoolean());
            Assert.Equal(3, document.RootElement.GetProperty("monitors").GetArrayLength());
            Assert.Equal("", spectreBuffer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Reporter.UseJson = originalJson;
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void JsonTargetExceptionRemainsOneStructuredFailedReportAndContinues()
    {
        var originalConsole = AnsiConsole.Console;
        var originalOut = Console.Out;
        var originalJson = Reporter.UseJson;
        var buffer = new StringWriter();
        var spectreBuffer = new StringWriter();
        var hardware = new ThrowingFirstBrightnessWriteHardware(FakeHardware.ThreeMonitorRig());

        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Out = new AnsiConsoleOutput(spectreBuffer)
            });
            Console.SetOut(buffer);
            Reporter.UseJson = true;

            Assert.Equal(
                ExitCode.Partial,
                SelfTestCommand.Run(Args(json: true), Context(hardware)));

            var documentText = Assert.Single(
                buffer.ToString().Split(
                    Environment.NewLine,
                    StringSplitOptions.RemoveEmptyEntries));
            using var document = JsonDocument.Parse(documentText);
            Assert.True(document.RootElement.GetProperty("anyFailed").GetBoolean());
            var monitors = document.RootElement.GetProperty("monitors");
            Assert.Equal(3, monitors.GetArrayLength());
            Assert.Contains(
                "target write failed",
                monitors[0].GetProperty("detail").GetString() ?? "",
                StringComparison.Ordinal);
            Assert.Contains(
                "original brightness 90 was confirmed restored",
                monitors[0].GetProperty("detail").GetString() ?? "",
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal("", spectreBuffer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Reporter.UseJson = originalJson;
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void OperandsAreRejectedBeforeContextCreationOrHardwareLocking()
    {
        var contextCreated = false;
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Exception? ownerFailure = null;
        var owner = new Thread(() =>
        {
            try
            {
                Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var heldLock));
                using (heldLock)
                {
                    acquired.Set();
                    release.Wait();
                }
            }
            catch (Exception exception)
            {
                ownerFailure = exception;
                acquired.Set();
            }
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));
        Assert.Null(ownerFailure);

        try
        {
            Assert.Equal(
                ExitCode.ConfigError,
                SelfTestCommand.Run(
                    Args(operands: ["unexpected"]),
                    () =>
                    {
                        contextCreated = true;
                        throw new InvalidOperationException("must not create context");
                    }));

            Assert.False(contextCreated);
        }
        finally
        {
            release.Set();
            Assert.True(owner.Join(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public void EveryHardwareCallOccursWhileTheCommandOwnsTheGlobalLock()
    {
        var hardware = new LockObservingHardware(FakeHardware.ThreeMonitorRig());

        Assert.Equal(ExitCode.Ok, SelfTestCommand.Run(Args(), Context(hardware)));

        Assert.True(hardware.CallsObserved > 0);
        Assert.False(hardware.SawUnlockedCall);
    }

    [Fact]
    public void HumanOutputEscapesConfiguredAliasAndHardwareSerial()
    {
        var originalConsole = AnsiConsole.Console;
        var hardware = new FakeHardware().Add(new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("[serial]", "Panel", 1),
            GdiName = @"\\.\DISPLAY1",
            Primary = true
        });
        hardware.PanelBySerial("[serial]").Values[VcpCode.Brightness] = 50;
        var config = new DdcMuxConfig
        {
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "[red]unsafe[/]",
                    EdidSerial = "[serial]",
                    Model = "Panel"
                }
            ]
        };

        try
        {
            AnsiConsole.Record();

            Assert.Equal(ExitCode.Ok, SelfTestCommand.Run(Args(), Context(hardware, config)));

            var output = AnsiConsole.ExportText();
            Assert.Contains("[red]unsafe[/]", output, StringComparison.Ordinal);
            Assert.Contains("[serial]", output, StringComparison.Ordinal);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void ProgramDispatchesSelfTestThroughTheInjectedContextFactory()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var contextCreated = 0;

        Assert.Equal(
            (int)ExitCode.Ok,
            Program.Run(
                ["selftest"],
                () =>
                {
                    contextCreated++;
                    return Context(hardware);
                }));

        Assert.Equal(1, contextCreated);
        Assert.NotEmpty(hardware.WriteLog);
        Assert.All(hardware.WriteLog, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
    }

    [Fact]
    public void SelfTestDoesNotRequireAProfile()
    {
        Assert.False(FirstRun.RequiresProfile("selftest"));
    }

    private sealed class LockObservingHardware(IMonitorHardware inner) : IMonitorHardware
    {
        public int CallsObserved { get; private set; }
        public bool SawUnlockedCall { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            ObserveLock();
            return inner.Enumerate();
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ObserveLock();
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            ObserveLock();
            return inner.ReadMany(monitor, codes);
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            ObserveLock();
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor)
        {
            ObserveLock();
            return inner.GetSupportedInputs(monitor);
        }

        public string? GetCapabilitiesString(MonitorRef monitor)
        {
            ObserveLock();
            return inner.GetCapabilitiesString(monitor);
        }

        private void ObserveLock()
        {
            CallsObserved++;
            var acquiredByOtherThread = false;
            var probe = new Thread(() =>
            {
                acquiredByOtherThread = HardwareLock.TryAcquire(
                    TimeSpan.Zero,
                    out var hardwareLock);
                hardwareLock?.Dispose();
            });

            probe.Start();
            Assert.True(probe.Join(TimeSpan.FromSeconds(2)));
            SawUnlockedCall |= acquiredByOtherThread;
        }
    }

    private sealed class ThrowingFirstBrightnessWriteHardware(FakeHardware inner)
        : IMonitorHardware
    {
        private bool _thrown;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            if (!_thrown && code == VcpCode.Brightness)
            {
                _thrown = true;
                throw new InvalidOperationException("target write failed");
            }

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
