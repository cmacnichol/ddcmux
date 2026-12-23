using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class InputProbeTests
{
    private static readonly TimeSpan NoHold = TimeSpan.Zero;

    private static SetupMonitor Panel(FakeHardware.Panel panel) =>
        new(panel.Identity, panel.GdiName, panel.Bounds, panel.Primary, [15u, 17u, 18u], 17);

    [Fact]
    public void ALiveInputIsReportedLiveAndTheOriginalIsRestored()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(18u, result.Observed);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
        Assert.Single(hardware.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void AnInputWithNoLiveSourceIsReportedAsSuchAndIsNotWrittenAgain()
    {
        // Spike 3: the panel accepts the write, finds no signal, auto-scans, and restores its
        // previous input after ~10s. Writing again would fight the firmware indefinitely.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.AutoReturn = (VcpCode.InputSelect, Target: 18, RevertTo: 17, ReadsBeforeRevert: 1);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.NoLiveSource, result.Verdict);

        // Exactly one write to 18: the probe, and no retry. Firmware already restored the input,
        // so an explicit revert would be unnecessary and would fight the panel.
        Assert.Single(hardware.WriteLog, entry => entry.Value == 18);
        Assert.DoesNotContain(hardware.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void AFailedReadIsTreatedAsPollAgainNotAsAMismatch()
    {
        // Measured: the panel stops answering DDC for ~800ms during a link re-sync.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.ReadsToFailAfterWrite = 3;

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void ATransientValueNobodyWroteDoesNotEndThePoll()
    {
        // The queue is consumed by every read, including the safety snapshot. Put the known
        // original first so the test proves restoration to 17 rather than a transient value.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.TransientReads.Enqueue(17);
        panel.TransientReads.Enqueue(15);
        panel.TransientReads.Enqueue(15);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
        Assert.Contains(hardware.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void APanelThatNeverAcceptsTheWriteIsUnreachableAndStillRestored()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.CodesThatNeverTake.Add(VcpCode.InputSelect);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.Unreachable, result.Verdict);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void ProbingTheInputTheMonitorIsAlreadyOnWritesNothing()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        var result = new InputProbe(hardware).Probe(Panel(panel), 17, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void AnUnreadablePanelIsNeverWrittenTo()
    {
        // Without a known original there is nothing to revert to. Refuse rather than strand it.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        panel.Values.Remove(VcpCode.InputSelect);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.Unreachable, result.Verdict);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void TheHoldCallbackTicksAndTheRevertStillHappens()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var ticks = 0;

        var result = new InputProbe(hardware)
            .Probe(Panel(panel), 18, TimeSpan.FromMilliseconds(300), _ => ticks++);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.True(ticks > 0, "The countdown callback never fired.");
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void AThrowingCountdownCallbackStillRevertsThePanel()
    {
        // The guarantee that matters: whatever goes wrong above, the user's display comes back.
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        Assert.Throws<InvalidOperationException>(() =>
            new InputProbe(hardware).Probe(
                Panel(panel), 18, TimeSpan.FromMilliseconds(300),
                _ => throw new InvalidOperationException("user aborted")));

        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void ProbingAnInputTheMonitorDoesNotHaveIsRejectedBeforeHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        Assert.Throws<SetupException>(() => new InputProbe(hardware).Probe(Panel(panel), 99, NoHold));
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void AStaleSetupSnapshotDoesNotDetermineTheRevertValue()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var staleMonitor = Panel(panel) with { CurrentInput = 15 };

        var result = new InputProbe(hardware).Probe(staleMonitor, 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void AStaleGdiNameIsResolvedBySerialBeforeTheSnapshotAndTargetWrite()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var intended = hardware.PanelBySerial("1002");
        var wrong = hardware.PanelBySerial("1001");
        var setup = Panel(intended);
        var staleName = intended.GdiName;
        intended.GdiName = @"\\.\DISPLAY42";
        wrong.GdiName = staleName;
        var wrongOriginal = wrong.Values[VcpCode.InputSelect];

        var result = new InputProbe(hardware).Probe(setup, 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(17u, intended.Values[VcpCode.InputSelect]);
        Assert.Equal(wrongOriginal, wrong.Values[VcpCode.InputSelect]);
        Assert.DoesNotContain(hardware.WriteLog, entry => entry.GdiName == staleName);
    }

    [Fact]
    public void PollingAndRestorationResolveAgainAfterTheTargetWriteMovesTheMonitor()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var wrong = inner.PanelBySerial("1001");
        var setup = Panel(intended);
        var hardware = new MoveAfterTargetWriteHardware(inner, intended, wrong);
        var wrongOriginal = wrong.Values[VcpCode.InputSelect];

        var result = new InputProbe(hardware).Probe(setup, 18, NoHold);

        Assert.Equal(ProbeVerdict.Live, result.Verdict);
        Assert.Equal(17u, intended.Values[VcpCode.InputSelect]);
        Assert.Equal(wrongOriginal, wrong.Values[VcpCode.InputSelect]);
        Assert.Contains(inner.WriteLog, entry => entry.GdiName == @"\\.\DISPLAY42" && entry.Value == 17);
    }

    [Fact]
    public void APanelMissingFromTheFreshTopologyIsNotReadOrWrittenThroughItsStaleName()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var intended = hardware.PanelBySerial("1002");
        var wrong = hardware.PanelBySerial("1001");
        var setup = Panel(intended);
        wrong.GdiName = intended.GdiName;
        intended.Absent = true;

        var result = new InputProbe(hardware).Probe(setup, 18, NoHold);

        Assert.Equal(ProbeVerdict.Unreachable, result.Verdict);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void AnAmbiguousFreshSerialIsNotReadOrWritten()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var intended = hardware.PanelBySerial("1002");
        var duplicate = new FakeHardware.Panel
        {
            Identity = intended.Identity,
            GdiName = @"\\.\DISPLAY42"
        };
        duplicate.Values[VcpCode.InputSelect] = 15;
        duplicate.Values[VcpCode.Brightness] = 50;
        hardware.Add(duplicate);

        var result = new InputProbe(hardware).Probe(Panel(intended), 18, NoHold);

        Assert.Equal(ProbeVerdict.Unreachable, result.Verdict);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Empty(hardware.WriteLog);
    }

    [Fact]
    public void ATargetWriteThatMutatesThenReturnsFalseIsStillRestored()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var hardware = new MutatingTargetWriteHardware(inner, throwAfterMutation: null);

        var result = new InputProbe(hardware).Probe(Panel(intended), 18, NoHold);

        Assert.Equal(ProbeVerdict.Unreachable, result.Verdict);
        Assert.Equal(17u, intended.Values[VcpCode.InputSelect]);
        Assert.Contains(inner.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void ATargetWriteThatMutatesThenThrowsIsRestoredWithoutReplacingTheFailure()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var failure = new InvalidOperationException("target write failed after mutation");
        var hardware = new MutatingTargetWriteHardware(inner, failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            new InputProbe(hardware).Probe(Panel(intended), 18, NoHold));

        Assert.Same(failure, thrown);
        Assert.Equal(17u, intended.Values[VcpCode.InputSelect]);
        Assert.Contains(inner.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void ARejectedTargetWriteWithAnUnconfirmedRestoreIsRevertFailed()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var intended = inner.PanelBySerial("1002");
        var hardware = new MutatingTargetWriteHardware(
            inner,
            throwAfterMutation: null,
            rejectRestore: true);

        var result = new InputProbe(hardware).Probe(Panel(intended), 18, NoHold);

        Assert.Equal(ProbeVerdict.RevertFailed, result.Verdict);
        Assert.Equal(18u, intended.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void AnUnconfirmedRevertIsReportedAndAttemptedOnlyOnce()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        var result = new InputProbe(hardware).Probe(
            Panel(panel),
            18,
            NoHold,
            _ => panel.CodesThatNeverTake.Add(VcpCode.InputSelect));

        Assert.Equal(ProbeVerdict.RevertFailed, result.Verdict);
        Assert.Equal(18u, panel.Values[VcpCode.InputSelect]);
        Assert.Single(hardware.WriteLog, entry => entry.Value == 17);
    }

    [Fact]
    public void AnUnobservedTargetWithAnUnconfirmedRevertReportsNoObservedValue()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hardware = new RestoreWriteFailureHardware(inner, targetIsNeverObserved: true);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.RevertFailed, result.Verdict);
        Assert.Null(result.Observed);
        Assert.Equal(1, hardware.RestoreWriteCalls);
    }

    [Fact]
    public void ARejectedRestoreWriteAfterTheTargetWasObservedIsRevertFailed()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var hardware = new RestoreWriteFailureHardware(inner, targetIsNeverObserved: false);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.RevertFailed, result.Verdict);
        Assert.Equal(18u, result.Observed);
        Assert.Equal(18u, panel.Values[VcpCode.InputSelect]);
        Assert.Equal(1, hardware.RestoreWriteCalls);
    }

    [Fact]
    public void AThrowingRestoreWriteWithoutAnExerciseFailureIsRevertFailed()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var restoreFailure = new InvalidOperationException("restore write failed");
        var hardware = new RestoreWriteFailureHardware(
            inner,
            targetIsNeverObserved: false,
            restoreFailure);

        var result = new InputProbe(hardware).Probe(Panel(panel), 18, NoHold);

        Assert.Equal(ProbeVerdict.RevertFailed, result.Verdict);
        Assert.Equal(18u, result.Observed);
        Assert.Equal(18u, panel.Values[VcpCode.InputSelect]);
        Assert.Equal(1, hardware.RestoreWriteCalls);
    }

    [Fact]
    public void AThrowingRestoreWriteIsAttachedWithoutReplacingTheExerciseFailure()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var exerciseFailure = new ApplicationException("exercise failed");
        var restoreFailure = new InvalidOperationException("restore write failed");
        var hardware = new RestoreWriteFailureHardware(
            inner,
            targetIsNeverObserved: false,
            restoreFailure);

        var thrown = Assert.Throws<ApplicationException>(() =>
            new InputProbe(hardware).Probe(
                Panel(panel),
                18,
                NoHold,
                _ => ThrowExercise(exerciseFailure)));

        Assert.Same(exerciseFailure, thrown);
        Assert.Contains(nameof(ThrowExercise), thrown.StackTrace ?? string.Empty);
        var restoration = Assert.IsType<InvalidOperationException>(
            thrown.Data["InputProbeRestorationFailure"]);
        var aggregate = Assert.IsType<AggregateException>(restoration.InnerException);
        Assert.Contains(restoreFailure, aggregate.InnerExceptions);
        Assert.Equal(18u, panel.Values[VcpCode.InputSelect]);
        Assert.Equal(1, hardware.RestoreWriteCalls);
    }

    private static void ThrowExercise(Exception failure) => throw failure;

    [Fact]
    public void AThrowingHardwareReadAfterTheWriteStillRestoresAndPreservesTheFailure()
    {
        var inner = FakeHardware.ThreeMonitorRig();
        var panel = inner.PanelBySerial("1002");
        var failure = new InvalidOperationException("read failed after write");
        var hardware = new ThrowingReadAfterWriteHardware(inner, failure);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            new InputProbe(hardware).Probe(Panel(panel), 18, NoHold));

        Assert.Same(failure, thrown);
        Assert.Equal(17u, panel.Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void AFailedRestorationIsAttachedWithoutReplacingTheExerciseFailure()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");
        var failure = new InvalidOperationException("user aborted");

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            new InputProbe(hardware).Probe(
                Panel(panel),
                18,
                NoHold,
                _ =>
                {
                    panel.CodesThatNeverTake.Add(VcpCode.InputSelect);
                    throw failure;
                }));

        Assert.Same(failure, thrown);
        var restoration = Assert.IsAssignableFrom<Exception>(
            thrown.Data["InputProbeRestorationFailure"]);
        Assert.Contains("17", restoration.Message);
        Assert.Equal(18u, panel.Values[VcpCode.InputSelect]);
    }

    private sealed class ThrowingReadAfterWriteHardware(
        FakeHardware inner,
        Exception failure) : IMonitorHardware
    {
        private bool _throwNextRead;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            if (_throwNextRead)
            {
                _throwNextRead = false;
                throw failure;
            }

            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            if (_throwNextRead)
            {
                _throwNextRead = false;
                throw failure;
            }
            return inner.ReadMany(monitor, codes);
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var accepted = inner.Write(monitor, code, value);
            if (accepted && code == VcpCode.InputSelect && value == 18)
                _throwNextRead = true;
            return accepted;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class RestoreWriteFailureHardware(
        FakeHardware inner,
        bool targetIsNeverObserved,
        Exception? restoreFailure = null) : IMonitorHardware
    {
        private bool _targetWriteAccepted;

        public int RestoreWriteCalls { get; private set; }

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            if (_targetWriteAccepted && targetIsNeverObserved && code == VcpCode.InputSelect)
                return new VcpReading(code, true, 15, 100);

            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = inner.ReadMany(monitor, codes).ToArray();
            if (_targetWriteAccepted && targetIsNeverObserved)
            {
                for (var index = 0; index < codes.Count; index++)
                    if (codes[index] == VcpCode.InputSelect)
                        readings[index] = new VcpReading(VcpCode.InputSelect, true, 15, 100);
            }
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            if (code == VcpCode.InputSelect && value == 18)
            {
                _targetWriteAccepted = true;
                return targetIsNeverObserved || inner.Write(monitor, code, value);
            }

            if (_targetWriteAccepted && code == VcpCode.InputSelect && value == 17)
            {
                RestoreWriteCalls++;
                if (restoreFailure is not null)
                    throw restoreFailure;
                return false;
            }

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class MoveAfterTargetWriteHardware(
        FakeHardware inner,
        FakeHardware.Panel intended,
        FakeHardware.Panel wrong) : IMonitorHardware
    {
        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            var accepted = inner.Write(monitor, code, value);
            if (code == VcpCode.InputSelect && value == 18)
            {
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

    private sealed class MutatingTargetWriteHardware(
        FakeHardware inner,
        Exception? throwAfterMutation,
        bool rejectRestore = false) : IMonitorHardware
    {
        private bool _targetAttempted;

        public IReadOnlyList<DiscoveredMonitor> Enumerate() => inner.Enumerate();

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            if (code == VcpCode.InputSelect && value == 18)
            {
                _targetAttempted = true;
                inner.Write(monitor, code, value);
                if (throwAfterMutation is not null)
                    throw throwAfterMutation;
                return false;
            }

            if (_targetAttempted && code == VcpCode.InputSelect && value == 17 && rejectRestore)
                return false;

            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }
}
