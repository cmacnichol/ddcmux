using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class SelfTestTests
{
    [Fact]
    public void AHealthyRigPassesEveryMonitorAndRestoresEveryBrightness()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var before = hardware.Enumerate()
            .ToDictionary(
                monitor => monitor.GdiName,
                monitor => hardware.Read(monitor.Ref, VcpCode.Brightness).Current);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(3, report.Results.Count);
        Assert.All(report.Results, result => Assert.Equal(SelfTestOutcome.Passed, result.Outcome));
        Assert.False(report.AnyFailed);

        foreach (var (gdiName, original) in before)
            Assert.Equal(
                original,
                hardware.Read(new MonitorRef(gdiName), VcpCode.Brightness).Current);
    }

    [Fact]
    public void EveryHardwareWriteAcrossHealthyAndFailurePathsUsesBrightnessOnly()
    {
        var healthy = FakeHardware.ThreeMonitorRig();
        var rejected = FakeHardware.ThreeMonitorRig();
        rejected.PanelBySerial("1002").CodesThatNeverTake.Add(VcpCode.Brightness);
        var notRestored = new SequencedHardware(restoreTakesEffect: false);

        new SelfTest(healthy).Run();
        new SelfTest(rejected).Run();
        new SelfTest(notRestored).Run();

        Assert.NotEmpty(healthy.WriteLog);
        Assert.NotEmpty(rejected.WriteLog);
        Assert.NotEmpty(notRestored.Writes);
        Assert.All(healthy.WriteLog, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
        Assert.All(rejected.WriteLog, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
        Assert.All(notRestored.Writes, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
    }

    [Fact]
    public void APanelThatCannotBeReadIsReportedUnreadableAndNeverWritten()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.Values.Remove(VcpCode.Brightness);

        var report = new SelfTest(hardware).Run();

        var result = report.Results.Single(row => row.Serial == "1002");
        Assert.Equal(SelfTestOutcome.Unreadable, result.Outcome);
        Assert.DoesNotContain(hardware.WriteLog, entry => entry.GdiName == panel.GdiName);
        Assert.True(report.AnyFailed);
    }

    [Fact]
    public void APanelThatIgnoresTheWriteIsReportedWriteRejected()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").CodesThatNeverTake.Add(VcpCode.Brightness);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(
            SelfTestOutcome.WriteRejected,
            report.Results.Single(row => row.Serial == "1002").Outcome);
    }

    [Fact]
    public void ATransientSnapshotReadFailureIsRetried()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 2;

        var report = new SelfTest(hardware).Run();

        Assert.Equal(
            SelfTestOutcome.Passed,
            report.Results.Single(row => row.Serial == "1002").Outcome);
    }

    [Fact]
    public void RestorationIsAttemptedWhenTheTargetWriteIsRejected()
    {
        var hardware = new SequencedHardware(targetAccepted: false);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(SelfTestOutcome.WriteRejected, Assert.Single(report.Results).Outcome);
        Assert.Equal(2, hardware.Writes.Count);
        Assert.Equal(90u, hardware.Writes[1].Value);
    }

    [Fact]
    public void RestorationIsAttemptedEvenWhenTargetVerificationFails()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var original = panel.Values[VcpCode.Brightness];
        panel.WritesToDrop = 1;

        new SelfTest(hardware).Run();

        Assert.Equal(original, panel.Values[VcpCode.Brightness]);
        Assert.Contains(
            hardware.WriteLog,
            entry => entry.GdiName == panel.GdiName &&
                     entry.Code == VcpCode.Brightness &&
                     entry.Value == original);
    }

    [Fact]
    public void AcceptedTargetWithUnconfirmedRestorationIsNotRestoredAndNeverPassed()
    {
        var hardware = new SequencedHardware(restoreTakesEffect: false);

        var report = new SelfTest(hardware).Run();

        var result = Assert.Single(report.Results);
        Assert.Equal(SelfTestOutcome.NotRestored, result.Outcome);
        Assert.True(report.AnyFailed);
    }

    [Fact]
    public void ALowRangePanelPassesOnlyAfterADistinctTargetAndOriginalAreConfirmed()
    {
        const uint current = 10;
        const uint maximum = 10;
        const uint expectedTarget = 5;
        var hardware = new SequencedHardware(
            initialBrightness: current,
            maximum: maximum);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(SelfTestOutcome.Passed, Assert.Single(report.Results).Outcome);
        Assert.Equal(
            [
                (VcpCode.Brightness, expectedTarget),
                (VcpCode.Brightness, current)
            ],
            hardware.Writes);
        Assert.Equal([current, expectedTarget, current], hardware.Reads);
        Assert.Equal(current, hardware.CurrentBrightness);
    }

    [Theory]
    [InlineData(0u, 1u)]
    [InlineData(1u, 1u)]
    public void ATinyRangeWithNoSafeNonzeroExerciseReportsNoSafeWrite(
        uint current,
        uint maximum)
    {
        var hardware = new SequencedHardware(
            initialBrightness: current,
            maximum: maximum);

        var result = Assert.Single(new SelfTest(hardware).Run().Results);

        Assert.Equal(SelfTestOutcome.WriteRejected, result.Outcome);
        Assert.Contains("no distinct brightness value", result.Detail, StringComparison.Ordinal);
        Assert.Empty(hardware.Writes);
    }

    [Fact]
    public void APostSnapshotHardwareExceptionBecomesAFailedResultAfterBestEffortRestoration()
    {
        var failure = new InvalidOperationException("target write failed");
        var hardware = new SequencedHardware(targetWriteFailure: failure);

        var result = Assert.Single(new SelfTest(hardware).Run().Results);

        Assert.Equal(SelfTestOutcome.WriteRejected, result.Outcome);
        Assert.Contains(failure.Message, result.Detail, StringComparison.Ordinal);
        Assert.Contains(
            "original brightness 90 was confirmed restored",
            result.Detail,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, hardware.Writes.Count);
        Assert.Equal(90u, hardware.Writes[1].Value);
        Assert.All(hardware.Writes, entry => Assert.Equal(VcpCode.Brightness, entry.Code));
    }

    [Fact]
    public void ARestorationWriteExceptionAfterSuccessfulExerciseIsNotRestoredAndNextMonitorContinues()
    {
        var hardware = new TwoPanelRestorationFailureHardware(
            firstTargetAccepted: true,
            throwOnFirstRestoreWrite: true);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(2, report.Results.Count);
        var failed = report.Results.Single(result => result.Serial == "first");
        Assert.Equal(SelfTestOutcome.NotRestored, failed.Outcome);
        Assert.Contains("restore write failed", failed.Detail, StringComparison.Ordinal);
        Assert.Equal(
            SelfTestOutcome.Passed,
            report.Results.Single(result => result.Serial == "second").Outcome);
        Assert.Contains(
            hardware.Writes,
            write => write.Serial == "second" && write.Value == 80);
    }

    [Fact]
    public void ARejectedTargetWithRestorationReadExceptionIncludesRestorationDetailAndContinues()
    {
        var hardware = new TwoPanelRestorationFailureHardware(
            firstTargetAccepted: false,
            throwOnFirstRestoreRead: true);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(2, report.Results.Count);
        var failed = report.Results.Single(result => result.Serial == "first");
        Assert.Equal(SelfTestOutcome.WriteRejected, failed.Outcome);
        Assert.Contains("never read back", failed.Detail, StringComparison.Ordinal);
        Assert.Contains("restore read failed", failed.Detail, StringComparison.Ordinal);
        Assert.Equal(
            SelfTestOutcome.Passed,
            report.Results.Single(result => result.Serial == "second").Outcome);
    }

    [Fact]
    public void AnExerciseExceptionResultRetainsRestorationFailureEvidence()
    {
        var exerciseFailure = new InvalidOperationException("target write failed");
        var restorationFailure = new InvalidOperationException("restore write failed");
        var hardware = new SequencedHardware(
            targetWriteFailure: exerciseFailure,
            restorationWriteFailure: restorationFailure);

        var result = Assert.Single(new SelfTest(hardware).Run().Results);

        Assert.Equal(SelfTestOutcome.WriteRejected, result.Outcome);
        Assert.Contains(exerciseFailure.Message, result.Detail, StringComparison.Ordinal);
        Assert.Contains(restorationFailure.Message, result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AnExerciseExceptionResultReportsWhenRestorationCannotBeConfirmed()
    {
        var exerciseFailure = new InvalidOperationException("target write failed");
        var hardware = new SequencedHardware(
            restoreTakesEffect: false,
            targetWriteFailure: exerciseFailure,
            targetMutatesBeforeFailure: true);

        var result = Assert.Single(new SelfTest(hardware).Run().Results);

        Assert.Equal(SelfTestOutcome.WriteRejected, result.Outcome);
        Assert.Contains(exerciseFailure.Message, result.Detail, StringComparison.Ordinal);
        Assert.Contains("restor", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PostWriteTopologyMoveRestoresTheExercisedPhysicalPanelBySerial()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var wrong = inner.PanelBySerial("1001");
        var intendedOriginal = intended.Values[VcpCode.Brightness];
        var wrongOriginal = wrong.Values[VcpCode.Brightness];
        var hardware = new MoveAfterTargetWriteHardware(inner, intended, wrong);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(
            SelfTestOutcome.Passed,
            report.Results.Single(result => result.Serial == intended.Identity.EdidSerial).Outcome);
        Assert.Equal(intendedOriginal, intended.Values[VcpCode.Brightness]);
        Assert.Equal(wrongOriginal, wrong.Values[VcpCode.Brightness]);
        Assert.Equal(intended.GdiName, inner.WriteLog[1].GdiName);
        Assert.Equal(intendedOriginal, inner.WriteLog[1].Value);
    }

    [Fact]
    public void MissingOrAmbiguousFreshIdentityFailsClosedWithoutWritingThatPanel()
    {
        var missingInner = FakeHardware.ThreeMonitorRig();
        var missingPanel = missingInner.PanelBySerial("1002");
        var missing = new DisappearAfterInitialEnumerationHardware(missingInner);

        var missingReport = new SelfTest(missing).Run();

        Assert.Equal(
            SelfTestOutcome.WriteRejected,
            missingReport.Results.Single(
                result => result.Serial == missingPanel.Identity.EdidSerial).Outcome);
        Assert.Contains(
            "restoration was not needed",
            missingReport.Results.Single(
                result => result.Serial == missingPanel.Identity.EdidSerial).Detail,
            StringComparison.Ordinal);
        Assert.Empty(missingInner.WriteLog);

        var ambiguousInner = FakeHardware.ThreeMonitorRig();
        var ambiguousPanel = ambiguousInner.PanelBySerial("1002");
        var ambiguous = new DuplicateAfterInitialEnumerationHardware(
            ambiguousInner,
            ambiguousPanel);

        var ambiguousReport = new SelfTest(ambiguous).Run();

        Assert.Equal(
            SelfTestOutcome.WriteRejected,
            ambiguousReport.Results.Single(
                result => result.Serial == ambiguousPanel.Identity.EdidSerial).Outcome);
        Assert.DoesNotContain(
            ambiguousInner.WriteLog,
            entry => entry.GdiName == ambiguousPanel.GdiName);
    }

    [Fact]
    public void TargetExceptionFailsOneMonitorAndContinuesWithTheNext()
    {
        var hardware = new TwoPanelRestorationFailureHardware(
            firstTargetAccepted: true,
            throwOnFirstTargetWrite: true);

        var report = new SelfTest(hardware).Run();

        Assert.Equal(SelfTestOutcome.WriteRejected, report.Results[0].Outcome);
        Assert.Contains("target write failed", report.Results[0].Detail, StringComparison.Ordinal);
        Assert.Equal(SelfTestOutcome.Passed, report.Results[1].Outcome);
        Assert.Contains(hardware.Writes, write => write.Serial == "second");
    }

    [Fact]
    public void AConfiguredAliasIsUsedInTheReportWhenOneExists()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "TopLeft",
                    EdidSerial = "1002",
                    Model = "Q27G2G4"
                }
            ]
        };

        var report = new SelfTest(hardware).Run(config);

        Assert.Equal("TopLeft", report.Results.Single(row => row.Serial == "1002").Alias);
        Assert.Contains(report.Results, row => row.Serial == "1001" && row.Alias == "-");
    }

    [Fact]
    public void NoMonitorsProducesAnEmptyReportRatherThanThrowing()
    {
        var report = new SelfTest(new FakeHardware()).Run();

        Assert.Empty(report.Results);
        Assert.False(report.AnyFailed);
    }

    private sealed class SequencedHardware(
        bool targetAccepted = true,
        bool restoreTakesEffect = true,
        Exception? targetWriteFailure = null,
        Exception? restorationWriteFailure = null,
        bool targetMutatesBeforeFailure = false,
        uint initialBrightness = 90,
        uint maximum = 100) : IMonitorHardware
    {
        private const string GdiName = @"\\.\DISPLAY1";
        private uint _brightness = initialBrightness;
        private int _writeAttempts;

        public List<(byte Code, uint Value)> Writes { get; } = [];
        public List<uint> Reads { get; } = [];
        public uint CurrentBrightness => _brightness;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
        [
            new(
                new MonitorIdentity("sequence", "Test Panel", 1),
                GdiName,
                "Test Panel",
                "test",
                null,
                true)
        ];

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            Reads.Add(_brightness);
            return new VcpReading(code, true, _brightness, maximum);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = new List<VcpReading>(codes.Count);
            foreach (var code in codes)
            {
                Reads.Add(_brightness);
                readings.Add(new VcpReading(code, true, _brightness, maximum));
            }
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Writes.Add((code, value));
            _writeAttempts++;

            if (_writeAttempts == 1)
            {
                if (targetWriteFailure is not null)
                {
                    if (targetMutatesBeforeFailure)
                        _brightness = value;
                    throw targetWriteFailure;
                }

                if (!targetAccepted)
                    return false;

                _brightness = value;
                return true;
            }

            if (restorationWriteFailure is not null)
                throw restorationWriteFailure;

            if (restoreTakesEffect)
                _brightness = value;

            return restoreTakesEffect;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new NotSupportedException();

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new NotSupportedException();
    }

    private sealed class TwoPanelRestorationFailureHardware(
        bool firstTargetAccepted,
        bool throwOnFirstTargetWrite = false,
        bool throwOnFirstRestoreWrite = false,
        bool throwOnFirstRestoreRead = false) : IMonitorHardware
    {
        private readonly Dictionary<string, uint> _brightness = new()
        {
            ["first"] = 90,
            ["second"] = 90
        };
        private readonly Dictionary<string, int> _writes = new()
        {
            ["first"] = 0,
            ["second"] = 0
        };
        private bool _firstRestoreReadArmed;

        public List<(string Serial, uint Value)> Writes { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
        [
            Monitor("first", 1),
            Monitor("second", 2)
        ];

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            var serial = Serial(monitor);
            if (serial == "first" && _firstRestoreReadArmed)
            {
                _firstRestoreReadArmed = false;
                throw new InvalidOperationException("restore read failed");
            }

            return new VcpReading(code, true, _brightness[serial], 100);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = new List<VcpReading>(codes.Count);
            foreach (var code in codes)
            {
                var serial = Serial(monitor);
                if (serial == "first" && _firstRestoreReadArmed)
                {
                    _firstRestoreReadArmed = false;
                    throw new InvalidOperationException("restore read failed");
                }
                readings.Add(new VcpReading(code, true, _brightness[serial], 100));
            }
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var serial = Serial(monitor);
            _writes[serial]++;
            Writes.Add((serial, value));

            if (serial == "first" && _writes[serial] == 1 && throwOnFirstTargetWrite)
                throw new InvalidOperationException("target write failed");

            if (serial == "first" && _writes[serial] == 1 && !firstTargetAccepted)
                return false;

            if (serial == "first" && _writes[serial] == 2)
            {
                if (throwOnFirstRestoreWrite)
                    throw new InvalidOperationException("restore write failed");

                _brightness[serial] = value;
                _firstRestoreReadArmed = throwOnFirstRestoreRead;
                return true;
            }

            _brightness[serial] = value;
            return true;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new NotSupportedException();

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new NotSupportedException();

        private static DiscoveredMonitor Monitor(string serial, uint uid) =>
            new(
                new MonitorIdentity(serial, "Test Panel", uid),
                $@"\\.\DISPLAY{uid}",
                "Test Panel",
                "test",
                null,
                uid == 1);

        private static string Serial(MonitorRef monitor) =>
            monitor.GdiName.EndsWith("1", StringComparison.Ordinal) ? "first" : "second";
    }

    private sealed class MoveAfterTargetWriteHardware(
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
            if (!_moved && monitor.GdiName == intended.GdiName && value != 90)
            {
                _moved = true;
                var old = intended.GdiName;
                intended.GdiName = @"\\.\DISPLAY42";
                wrong.GdiName = old;
            }

            return accepted;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class DisappearAfterInitialEnumerationHardware(FakeHardware inner)
        : IMonitorHardware
    {
        private int _enumerations;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
            ++_enumerations <= 2 ? inner.Enumerate() : [];

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);
        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);
        public bool Write(MonitorRef monitor, byte code, uint value) =>
            inner.Write(monitor, code, value);
        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class DuplicateAfterInitialEnumerationHardware(
        FakeHardware inner,
        FakeHardware.Panel intended) : IMonitorHardware
    {
        private int _enumerations;

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            var live = inner.Enumerate();
            if (++_enumerations <= 2)
                return live;

            return
            [
                .. live,
                new(
                    intended.Identity,
                    @"\\.\DISPLAY99",
                    intended.Identity.Model,
                    "duplicate",
                    intended.Bounds,
                    false)
            ];
        }

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);
        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) => inner.ReadMany(monitor, codes);
        public bool Write(MonitorRef monitor, byte code, uint value) =>
            inner.Write(monitor, code, value);
        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);
        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
