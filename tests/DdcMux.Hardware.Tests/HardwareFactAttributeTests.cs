using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Hardware.Tests;

public sealed class HardwareFactAttributeTests
{
    [Fact]
    public void AnUnavailableMonitorEnvironmentCarriesAnExplicitSkipReason()
    {
        var attribute = new MonitorHardwareFactAttribute(_ => "1", () => false);

        Assert.Contains("No active monitor", attribute.Skip, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAvailableMonitorEnvironmentRunsTheTest()
    {
        Assert.Null(new MonitorHardwareFactAttribute(_ => "1", () => true).Skip);
        Assert.Null(new BrightnessHardwareFactAttribute(_ => "1", () => true).Skip);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    public void WithoutTheOptInMonitorsAreNeitherTestedNorProbed(string? optIn)
    {
        var probes = 0;
        bool Probe()
        {
            probes++;
            return true;
        }

        var monitor = new MonitorHardwareFactAttribute(_ => optIn, Probe);
        var brightness = new BrightnessHardwareFactAttribute(_ => optIn, Probe);

        Assert.Contains("DDCMUX_RUN_HARDWARE_TESTS=1", monitor.Skip, StringComparison.Ordinal);
        Assert.Contains("DDCMUX_RUN_HARDWARE_TESTS=1", brightness.Skip, StringComparison.Ordinal);
        Assert.Equal(0, probes);
    }

    [Fact]
    public void AnEmptyExecutionSnapshotFailsInsteadOfPassingVacuously()
    {
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
                Array.Empty<string>(),
                "Displays disappeared after discovery."));
    }

    [Fact]
    public void ANonEmptyExecutionSnapshotContinues()
    {
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            new[] { "display" },
            "Displays disappeared after discovery.");
    }

    [Fact]
    public void BrightnessSelectionSkipsUnreadableAndUnsafePanelsAndReturnsAnExercisableOne()
    {
        var hardware = new CandidateBrightnessHardware();

        var found = HardwareTestEnvironment.TryFindExercisableBrightness(
            hardware,
            out var monitor,
            out var reading);

        Assert.True(found);
        Assert.Equal("exercisable", monitor.Identity.EdidSerial);
        Assert.True(reading.Ok);
        Assert.True(BrightnessFlashIdentifier.TrySelectSafeTarget(reading, out var target));
        Assert.NotEqual(reading.Current, target);
        Assert.NotEqual(0u, target);
        Assert.Equal(
            [@"\\.\DISPLAY1", @"\\.\DISPLAY2", @"\\.\DISPLAY3"],
            hardware.ReadNames);
    }

    [Fact(Skip = "Forced unavailable path proves the xUnit v2 runner reports static skips.")]
    public void ADiscoveryTimeSkipIsReportedAsSkippedRatherThanExecuted()
    {
        throw new InvalidOperationException("A statically skipped test must not execute.");
    }

    private sealed class CandidateBrightnessHardware : IMonitorHardware
    {
        public List<string> ReadNames { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
        [
            Monitor("unreadable", @"\\.\DISPLAY1", 1),
            Monitor("unsafe", @"\\.\DISPLAY2", 2),
            Monitor("exercisable", @"\\.\DISPLAY3", 3)
        ];

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            ReadNames.Add(monitor.GdiName);
            return monitor.GdiName switch
            {
                @"\\.\DISPLAY1" => new VcpReading(code, false, 0, 0),
                @"\\.\DISPLAY2" => new VcpReading(code, true, 1, 1),
                _ => new VcpReading(code, true, 50, 100)
            };
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = new List<VcpReading>(codes.Count);
            foreach (var code in codes)
            {
                ReadNames.Add(monitor.GdiName);
                readings.Add(monitor.GdiName switch
                {
                    @"\\.\DISPLAY1" => new VcpReading(code, false, 0, 0),
                    @"\\.\DISPLAY2" => new VcpReading(code, true, 1, 1),
                    _ => new VcpReading(code, true, 50, 100)
                });
            }
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            throw new NotSupportedException();

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new NotSupportedException();

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new NotSupportedException();

        private static DiscoveredMonitor Monitor(string serial, string gdiName, uint uid) =>
            new(
                new MonitorIdentity(serial, "Panel", uid),
                gdiName,
                "Panel",
                "test",
                null,
                uid == 1);
    }
}
