using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Hardware.Tests;

public sealed class Win32IdentifierTests
{
    [Fact]
    public void DesktopBoundsSelectOverlayIdentificationMethod()
    {
        var hardware = new RecordingHardware();
        var identifier = new Win32Identifier(
            hardware,
            new StatusIdentifier(active: true),
            showOverlay: (_, _) => new Disposable());

        using var identification = identifier.Identify(
            hardware.SetupMonitor(new ScreenBounds(0, 0, 100, 100)), 1, 1);

        Assert.Equal(
            IdentificationMethod.Overlay,
            Assert.IsAssignableFrom<IIdentificationDetails>(identification).Method);
        Assert.True(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
    }

    [Fact]
    public void MissingDesktopBoundsSelectBrightnessFallbackIdentificationMethod()
    {
        var hardware = new RecordingHardware { EnumeratedBounds = null };
        var identifier = new Win32Identifier(
            hardware,
            new StatusIdentifier(active: true),
            showOverlay: (_, _) => throw new Xunit.Sdk.XunitException("Overlay must not be shown."));

        using var identification = identifier.Identify(hardware.SetupMonitor(bounds: null), 1, 1);

        Assert.Equal(
            IdentificationMethod.BrightnessFallback,
            Assert.IsAssignableFrom<IIdentificationDetails>(identification).Method);
        Assert.True(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
    }

    [Fact]
    public void InactiveFallbackReportsUnavailableIdentificationMethod()
    {
        var hardware = new RecordingHardware();
        var identifier = new Win32Identifier(
            hardware,
            new StatusIdentifier(active: false),
            showOverlay: (_, _) => null);

        using var identification = identifier.Identify(hardware.SetupMonitor(bounds: null), 1, 1);

        Assert.Equal(
            IdentificationMethod.Unavailable,
            Assert.IsAssignableFrom<IIdentificationDetails>(identification).Method);
        Assert.False(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
    }

    [Fact]
    public void DisabledFallbackTouchesNoHardwareWhenTheMonitorHasNoBounds()
    {
        var hardware = new RecordingHardware();

        using (new Win32Identifier(hardware, allowBrightnessFallback: false)
                   .Identify(hardware.SetupMonitor(bounds: null), 1, 1)) { }

        Assert.Empty(hardware.Writes);
    }

    [Fact]
    public void DisabledFallbackTouchesNoHardwareWhenTheOverlayIsUnavailable()
    {
        var hardware = new RecordingHardware();
        var identifier = new Win32Identifier(
            hardware,
            allowBrightnessFallback: false,
            showOverlay: (_, _) => null);

        using var identification = identifier.Identify(
            hardware.SetupMonitor(new ScreenBounds(0, 0, 100, 100)), 1, 1);

        Assert.Empty(hardware.Writes);
        Assert.False(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
    }

    [Fact]
    public void ExplicitSetupStillFallsBackToBrightnessWhenTheOverlayIsUnavailable()
    {
        var hardware = new RecordingHardware();
        var identifier = new Win32Identifier(
            hardware,
            allowBrightnessFallback: true,
            showOverlay: (_, _) => null);

        var identification = identifier.Identify(
            hardware.SetupMonitor(new ScreenBounds(0, 0, 100, 100)), 1, 1);

        Assert.True(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
        identification.Dispose();
        Assert.Equal([50u, 90u], hardware.Writes);
    }

    [Fact]
    public void OverlayPlacementUsesFreshTopologyRatherThanTheSetupSnapshot()
    {
        var hardware = new RecordingHardware
        {
            EnumeratedBounds = new ScreenBounds(500, 20, 300, 200)
        };
        ScreenBounds? shownAt = null;
        var identifier = new Win32Identifier(
            hardware,
            allowBrightnessFallback: true,
            showOverlay: (bounds, _) =>
            {
                shownAt = bounds;
                return new Disposable();
            });

        using var identification = identifier.Identify(
            hardware.SetupMonitor(new ScreenBounds(0, 0, 100, 100)), 1, 1);

        Assert.Equal(hardware.EnumeratedBounds, shownAt);
        Assert.True(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
        Assert.Empty(hardware.Writes);
    }

    [Fact]
    public void MissingFreshIdentityFailsClosedWithoutOverlayOrBrightnessWrite()
    {
        var hardware = new RecordingHardware { Absent = true };
        var overlayCalls = 0;
        var identifier = new Win32Identifier(
            hardware,
            allowBrightnessFallback: true,
            showOverlay: (_, _) =>
            {
                overlayCalls++;
                return new Disposable();
            });

        using var identification = identifier.Identify(
            hardware.SetupMonitor(new ScreenBounds(0, 0, 100, 100)), 1, 1);

        Assert.Equal(0, overlayCalls);
        Assert.Empty(hardware.Writes);
        Assert.False(Assert.IsAssignableFrom<IIdentificationStatus>(identification).IsActive);
    }

    private sealed class RecordingHardware : IMonitorHardware
    {
        private readonly MonitorIdentity _identity = new("serial", "model", 1);
        private uint _brightness = 90;

        public List<uint> Writes { get; } = [];
        public bool Absent { get; init; }
        public ScreenBounds? EnumeratedBounds { get; init; } =
            new(0, 0, 100, 100);

        public SetupMonitor SetupMonitor(ScreenBounds? bounds) =>
            new(_identity, @"\\.\DISPLAY1", bounds, true, [17u], 17);

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
            Absent
                ? []
                :
                [
                    new(
                        _identity,
                        @"\\.\DISPLAY1",
                        "model",
                        "path",
                        EnumeratedBounds,
                        true)
                ];

        public VcpReading Read(MonitorRef monitor, byte code) =>
            new(code, true, _brightness, 100);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            codes.Select(code => new VcpReading(code, true, _brightness, 100)).ToArray();

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Writes.Add(value);
            _brightness = value;
            return true;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            new(VcpCode.InputSelect, [17u], true);

        public string? GetCapabilitiesString(MonitorRef monitor) => null;
    }

    private sealed class Disposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class StatusIdentifier(bool active) : IMonitorIdentifier
    {
        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total) => new StatusHandle(active);

        private sealed class StatusHandle(bool active) : IDisposable, IIdentificationStatus
        {
            public bool IsActive => active;

            public void Dispose() { }
        }
    }
}
