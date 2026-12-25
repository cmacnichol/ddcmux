using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class IdentifierTests
{
    private static SetupMonitor Panel(FakeHardware.Panel panel) =>
        new(panel.Identity, panel.GdiName, panel.Bounds, panel.Primary, [15u, 17u, 18u], 17);

    [Fact]
    public void TheBrightnessFlashRestoresTheOriginalValueOnDispose()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];

        var identifier = new BrightnessFlashIdentifier(hardware);
        using (identifier.Identify(Panel(panel), ordinal: 1, total: 3))
        {
            Assert.NotEqual(original, panel.Values[VcpCode.Brightness]);
        }

        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
    }

    [Fact]
    public void TheFlashOnlyEverTouchesBrightness()
    {
        // Writing input select to identify a monitor would switch the user's display away
        // mid-wizard. Brightness is the only safe code.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        using (new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3)) { }

        Assert.All(hardware.WriteLog, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
    }

    [Fact]
    public void TheFlashOnlyEverTouchesTheNamedMonitor()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        using (new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3)) { }

        Assert.All(hardware.WriteLog, entry => Assert.Equal(panel.GdiName, entry.GdiName));
    }

    [Fact]
    public void APanelThatCannotBeReadIsNotWrittenTo()
    {
        // Without a known original there is nothing to restore to, so never write at all.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.Values.Remove(VcpCode.Brightness);

        using (new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3)) { }

        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void DisposingTwiceRestoresOnlyOnce()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        var handle = new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3);
        handle.Dispose();
        var afterFirst = hardware.WriteCalls;
        handle.Dispose();

        Assert.Equal(afterFirst, hardware.WriteCalls);
    }

    [Fact]
    public void TheNullIdentifierTouchesNothing()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        using (NullIdentifier.Instance.Identify(Panel(hardware.PanelBySerial("1002")), 1, 3)) { }

        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void TheFakeIdentifierRecordsWhatWasIdentifiedAndWhenItEnded()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();

        var handle = identifier.Identify(Panel(hardware.PanelBySerial("1002")), 1, 3);
        Assert.Equal(1, identifier.Active);

        handle.Dispose();

        Assert.Equal([@"\\.\DISPLAY17"], identifier.Identified);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void ARejectedFlashWriteIsNotRestoredOnDispose()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new RejectingWriteHardware(inner);

        using (new BrightnessFlashIdentifier(hardware).Identify(
                   Panel(inner.PanelBySerial("1002")), 1, 3)) { }

        Assert.Equal(1, hardware.WriteCalls);
    }

    [Fact]
    public void ACurrentValueAboveTheReportedMaximumIsNotWritten()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new ReadingOverrideHardware(
            inner, new VcpReading(VcpCode.Brightness, true, Current: 100, Maximum: 20));

        using (new BrightnessFlashIdentifier(hardware).Identify(
                   Panel(inner.PanelBySerial("1002")), 1, 3)) { }

        Assert.Empty(inner.WriteLog);
    }

    [Fact]
    public void ACurrentValueAboveTheFallbackMaximumIsNotWritten()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new ReadingOverrideHardware(
            inner, new VcpReading(VcpCode.Brightness, true, Current: 101, Maximum: 0));

        using (new BrightnessFlashIdentifier(hardware).Identify(
                   Panel(inner.PanelBySerial("1002")), 1, 3)) { }

        Assert.Empty(inner.WriteLog);
    }

    [Fact]
    public void AStaleGdiNameIsResolvedBySerialBeforeBrightnessIsReadOrWritten()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var intended = hardware.PanelBySerial("1002");
        var wrong = hardware.PanelBySerial("1001");
        var setup = Panel(intended);
        var staleName = intended.GdiName;
        intended.GdiName = @"\\.\DISPLAY42";
        wrong.GdiName = staleName;
        var wrongOriginal = wrong.Values[VcpCode.Brightness];

        using (new BrightnessFlashIdentifier(hardware).Identify(setup, 1, 3)) { }

        Assert.Equal(90u, intended.Values[VcpCode.Brightness]);
        Assert.Equal(wrongOriginal, wrong.Values[VcpCode.Brightness]);
        Assert.DoesNotContain(hardware.WriteLog, entry => entry.GdiName == staleName);
    }

    [Fact]
    public void MissingAndAmbiguousFreshIdentitiesAreNotReadOrWritten()
    {
        var missingHardware = FakeHardware.ThreeMonitorRig();
        var missing = missingHardware.PanelBySerial("1002");
        var missingSetup = Panel(missing);
        missing.Absent = true;

        using (new BrightnessFlashIdentifier(missingHardware).Identify(missingSetup, 1, 3)) { }

        Assert.Equal(0, missingHardware.ReadCalls);
        Assert.Empty(missingHardware.WriteLog);

        var ambiguousHardware = FakeHardware.ThreeMonitorRig();
        var ambiguous = ambiguousHardware.PanelBySerial("1002");
        var duplicate = new FakeHardware.Panel
        {
            Identity = ambiguous.Identity,
            GdiName = @"\\.\DISPLAY42"
        };
        duplicate.Values[VcpCode.Brightness] = 50;
        ambiguousHardware.Add(duplicate);

        using (new BrightnessFlashIdentifier(ambiguousHardware).Identify(
                   Panel(ambiguous), 1, 3)) { }

        Assert.Equal(0, ambiguousHardware.ReadCalls);
        Assert.Empty(ambiguousHardware.WriteLog);
    }

    [Fact]
    public void AOneOfOneBrightnessRangeIsNotFlashedToBlack()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var hardware = new ReadingOverrideHardware(
            inner, new VcpReading(VcpCode.Brightness, true, Current: 1, Maximum: 1));

        using (new BrightnessFlashIdentifier(hardware).Identify(
                   Panel(inner.PanelBySerial("1002")), 1, 3)) { }

        Assert.Empty(inner.WriteLog);
    }

    [Theory]
    [InlineData(false, 50u, 100u, false, 0u)]
    [InlineData(true, 0u, 100u, false, 0u)]
    [InlineData(true, 1u, 1u, false, 0u)]
    [InlineData(true, 1u, 2u, true, 2u)]
    [InlineData(true, 2u, 2u, true, 1u)]
    public void SafeTargetSelectionMatchesAnActuallyExercisableBrightness(
        bool ok,
        uint current,
        uint maximum,
        bool expected,
        uint expectedTarget)
    {
        var selected = BrightnessFlashIdentifier.TrySelectSafeTarget(
            new VcpReading(VcpCode.Brightness, ok, current, maximum),
            out var target);

        Assert.Equal(expected, selected);
        Assert.Equal(expectedTarget, target);
        if (selected)
        {
            Assert.NotEqual(current, target);
            Assert.NotEqual(0u, target);
        }
    }

    [Fact]
    public void ALowRangeFlashUsesADistinctNonzeroValue()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        panel.Values[VcpCode.Brightness] = 2;
        var hardware = new ReadingOverrideHardware(
            inner, new VcpReading(VcpCode.Brightness, true, Current: 2, Maximum: 2));

        using (new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3)) { }

        Assert.DoesNotContain(inner.WriteLog, entry => entry.Value == 0);
        Assert.Contains(inner.WriteLog, entry => entry.Value == 1);
    }

    [Fact]
    public void AFlashWriteThatMutatesThenReturnsFalseIsRestored()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        var hardware = new MutatingFlashWriteHardware(inner, failure: null);

        using (new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3)) { }

        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
    }

    [Fact]
    public void AFlashWriteThatMutatesThenThrowsIsRestoredWithoutReplacingTheFailure()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        var failure = new InvalidOperationException("flash failed after mutation");
        var hardware = new MutatingFlashWriteHardware(inner, failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3));

        Assert.Same(failure, thrown);
        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
    }

    [Fact]
    public void DisposeReResolvesAfterTheFlashMovesTheMonitor()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var wrong = inner.PanelBySerial("1001");
        var original = intended.Values[VcpCode.Brightness];
        var wrongOriginal = wrong.Values[VcpCode.Brightness];
        var hardware = new MoveAfterFlashHardware(inner, intended, wrong);

        using (var handle =
               new BrightnessFlashIdentifier(hardware).Identify(Panel(intended), 1, 3))
        {
            Assert.True(Assert.IsAssignableFrom<IIdentificationStatus>(handle).IsActive);
            Assert.NotEqual(original, intended.Values[VcpCode.Brightness]);
            Assert.NotEqual(0u, intended.Values[VcpCode.Brightness]);
            Assert.Equal(wrongOriginal, wrong.Values[VcpCode.Brightness]);
        }

        Assert.Equal(original, intended.Values[VcpCode.Brightness]);
        Assert.Equal(wrongOriginal, wrong.Values[VcpCode.Brightness]);
        Assert.Equal(intended.GdiName, inner.WriteLog[^1].GdiName);
        Assert.Equal(original, inner.WriteLog[^1].Value);
    }

    [Fact]
    public void DisposeSurfacesARejectedOrUnconfirmedRestoration()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hardware = new RejectedRestoreHardware(inner);
        var handle = new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3);

        var thrown = Assert.Throws<BrightnessRestoreException>(() => handle.Dispose());

        Assert.Contains("restore", thrown.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1002", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInterruptedRestoreCanBeRetriedAndIsVerified()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        var hardware = new RejectFirstRestoreHardware(inner);
        var handle = new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3);

        Assert.Throws<BrightnessRestoreException>(() => handle.Dispose());
        Assert.NotEqual(original, panel.Values[VcpCode.Brightness]);

        handle.Dispose();

        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
        Assert.Equal(3, hardware.BrightnessWrites);
    }

    [Fact]
    public void DisposeRequiresAnAcknowledgedRestoreEvenIfThePanelAlreadyReturned()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        var handle = new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3);
        panel.Values[VcpCode.Brightness] = original;

        handle.Dispose();

        Assert.Single(hardware.WriteLog, entry => entry.Value == original);
    }

    [Fact]
    public void AnAcknowledgedButIgnoredFlashIsRestoredBeforeReturningAnInactiveHandle()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        var hardware = new IgnoredTargetFlashHardware(inner);

        var handle = new BrightnessFlashIdentifier(hardware).Identify(Panel(panel), 1, 3);

        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
        Assert.Equal(2, hardware.WriteCalls);
        var writesBeforeDispose = hardware.WriteCalls;

        handle.Dispose();

        Assert.Equal(writesBeforeDispose, hardware.WriteCalls);
    }

    private sealed class RejectingWriteHardware(FakeHardware inner) : IMonitorHardware
    {
        public int WriteCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            WriteCalls++;
            return false;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class ReadingOverrideHardware(FakeHardware inner, VcpReading reading)
        : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => reading;

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            codes.Select(code => reading with { Code = code }).ToArray();

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            inner.Write(monitor, code, value);

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class MutatingFlashWriteHardware(
        FakeHardware inner,
        Exception? failure) : IMonitorHardware
    {
        private int _brightnessWrites;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var accepted = inner.Write(monitor, code, value);
            if (code == VcpCode.Brightness && ++_brightnessWrites == 1)
            {
                if (failure is not null)
                    throw failure;
                return false;
            }

            return accepted;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class MoveAfterFlashHardware(
        FakeHardware inner,
        FakeHardware.Panel intended,
        FakeHardware.Panel wrong) : IMonitorHardware
    {
        private bool _moved;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var accepted = inner.Write(monitor, code, value);
            if (!_moved && code == VcpCode.Brightness)
            {
                _moved = true;
                var oldName = intended.GdiName;
                intended.GdiName = @"\\.\DISPLAY42";
                wrong.GdiName = oldName;
            }

            return accepted;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class RejectedRestoreHardware(FakeHardware inner) : IMonitorHardware
    {
        private int _brightnessWrites;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            if (code == VcpCode.Brightness && ++_brightnessWrites > 1)
                return false;

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class IgnoredTargetFlashHardware(FakeHardware inner) : IMonitorHardware
    {
        public int WriteCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            WriteCalls++;
            if (WriteCalls == 1)
                return true;

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class RejectFirstRestoreHardware(FakeHardware inner) : IMonitorHardware
    {
        public int BrightnessWrites { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            if (code == VcpCode.Brightness && ++BrightnessWrites == 2)
                return false;

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
