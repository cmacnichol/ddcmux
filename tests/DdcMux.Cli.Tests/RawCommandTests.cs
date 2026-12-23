using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public class RawCommandTests
{
    private static CommandContext ContextFor(FakeHardware hardware) => new(
        new DdcMuxConfig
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
        },
        Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
        hardware);

    [Fact]
    public void GetPrintsOnlyTheBareDecimalValue()
    {
        var originalOut = Console.Out;
        var output = new StringWriter();
        var hardware = FakeHardware.ThreeMonitorRig();

        try
        {
            Console.SetOut(output);

            var exit = RawCommand.RunGet(
                new ParsedArgs("get", ["TopLeft", "10"], false, false, false),
                ContextFor(hardware));

            Assert.Equal(ExitCode.Ok, exit);
            Assert.Equal($"90{Environment.NewLine}", output.ToString());
            Assert.Equal(1, hardware.ReadCalls);
            Assert.Equal(0, hardware.WriteCalls);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public void SetParsesHexCodeAndDecimalValueWithoutVerification()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var exit = RawCommand.RunSet(
            new ParsedArgs("set", ["TopLeft", "10", "80"], true, false, false),
            ContextFor(hardware));

        Assert.Equal(ExitCode.Ok, exit);
        Assert.Equal(80u, hardware.PanelBySerial("1002").Values[VcpCode.Brightness]);
        var write = Assert.Single(hardware.WriteLog);
        Assert.Equal(VcpCode.Brightness, write.Code);
        Assert.Equal(80u, write.Value);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetByGdiNameReachesThatMonitorWhenItHasNoReadableEdid(bool noVerify)
    {
        var hardware = new FakeHardware();
        foreach (var uid in new uint[] { 1, 2 })
        {
            var panel = new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("", "Generic", uid),
                GdiName = $@"\\.\DISPLAY{uid}"
            };
            panel.Values[VcpCode.Brightness] = 50;
            hardware.Add(panel);
        }

        var exit = RawCommand.RunSet(
            new ParsedArgs("set", [@"\\.\DISPLAY2", "10", "70"], noVerify, false, false),
            ContextFor(hardware));

        Assert.Equal(ExitCode.Ok, exit);
        Assert.Equal((@"\\.\DISPLAY2", VcpCode.Brightness, 70u), Assert.Single(hardware.WriteLog));
    }

    [Fact]
    public void VerifiedSetRetainsLegacySettleForAnUncharacterizedCode()
    {
        const byte uncharacterizedCode = 0x12;
        var hardware = FakeHardware.ThreeMonitorRig();

        var exit = RawCommand.RunSet(
            new ParsedArgs("set", ["TopLeft", "12", "40"], false, false, false),
            ContextFor(hardware));

        Assert.Equal(ExitCode.Ok, exit);
        Assert.Equal(40u, hardware.PanelBySerial("1002").Values[uncharacterizedCode]);
        var write = Assert.Single(hardware.WriteLog);
        Assert.Equal(uncharacterizedCode, write.Code);
        Assert.True(hardware.ReadCalls > 0);
    }

    [Fact]
    public void NoVerifySetReportsAnUnacknowledgedHardwareWriteAsFailed()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new FalseReturningWriteHardware(inner);
        var context = ContextFor(inner) with { Hardware = hardware };
        var originalOut = Console.Out;
        var logPath = Path.Combine(Path.GetTempPath(), $"ddcmux-noack-{Guid.NewGuid():N}.log");

        try
        {
            Console.SetOut(TextWriter.Null);

            var exit = RawCommand.RunSet(
                new ParsedArgs("set", ["TopLeft", "10", "80"], true, false, false),
                () => context,
                logPath);

            Assert.Equal(ExitCode.Partial, exit);
        }
        finally
        {
            Console.SetOut(originalOut);
            File.Delete(logPath);
        }

        Assert.Equal(80u, inner.PanelBySerial("1002").Values[VcpCode.Brightness]);
        Assert.Single(inner.WriteLog);
        Assert.Equal(0, inner.ReadCalls);
    }

    [Fact]
    public void InvalidVcpReturnsConfigErrorWithoutTouchingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var exit = RawCommand.RunGet(
            new ParsedArgs("get", ["TopLeft", "0x10"], false, false, false),
            ContextFor(hardware));

        Assert.Equal(ExitCode.ConfigError, exit);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("4294967296")]
    public void InvalidDecimalValueReturnsConfigErrorWithoutTouchingHardware(string value)
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var exit = RawCommand.RunSet(
            new ParsedArgs("set", ["TopLeft", "10", value], false, false, false),
            ContextFor(hardware));

        Assert.Equal(ExitCode.ConfigError, exit);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void GetAndSetOwnTheGlobalLockDuringEveryHardwareCall()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new LockObservingHardware(inner);
        var context = ContextFor(inner) with { Hardware = hardware };
        var originalOut = Console.Out;

        try
        {
            Console.SetOut(TextWriter.Null);
            Assert.Equal(
                ExitCode.Ok,
                RawCommand.RunGet(
                    new ParsedArgs("get", ["TopLeft", "10"], false, false, false),
                    context));
            Assert.Equal(
                ExitCode.Ok,
                RawCommand.RunSet(
                    new ParsedArgs("set", ["TopLeft", "10", "80"], true, false, false),
                    context));
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        Assert.True(hardware.CallsObserved > 0);
        Assert.False(hardware.SawUnlockedCall);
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
            var thread = new Thread(() =>
            {
                acquiredByOtherThread = HardwareLock.TryAcquire(TimeSpan.Zero, out var handle);
                handle?.Dispose();
            });

            thread.Start();
            thread.Join();
            SawUnlockedCall |= acquiredByOtherThread;
        }
    }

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
}
