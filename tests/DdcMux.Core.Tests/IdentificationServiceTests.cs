using DdcMux.Core.Setup;
using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class IdentificationServiceTests
{
    [Fact]
    public void ResolvesConfiguredAliasesAndReportsTheirFriendlyName()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();

        var result = Service(hardware, identifier).Identify(
            Config(), "TopRight", all: false, durationSeconds: 3, CancellationToken.None);

        var row = Assert.Single(result);
        Assert.Equal("TopRight", row.Alias);
        Assert.Equal("1001", row.EdidSerial);
        Assert.Equal("Q27G2G4", row.Model);
        Assert.Equal(IdentificationMethod.Overlay, row.Method);
        Assert.Equal("Displayed", row.Outcome);
        Assert.Equal([@"\\.\DISPLAY18"], identifier.Identified);
    }

    [Fact]
    public void ResolvesLiveSerialBeforeSetup()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Service(hardware, new FakeIdentifier()).Identify(
            config: null, target: "DEMO000001", all: false, durationSeconds: 2,
            CancellationToken.None);

        var row = Assert.Single(result);
        Assert.Equal("DEMO000001", row.Alias);
        Assert.Equal("DEMO000001", row.EdidSerial);
    }

    [Fact]
    public void AllUsesOneFreshEnumerationAndConnectedMonitorOrder()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1001").Absent = true;
        var identifier = new FakeIdentifier();

        var result = Service(hardware, identifier).Identify(
            Config(), target: null, all: true, durationSeconds: 1, CancellationToken.None);

        Assert.Equal(1, hardware.EnumerateCalls);
        Assert.Equal(["1002", "DEMO000001"], result.Select(row => row.EdidSerial));
        Assert.Equal([@"\\.\DISPLAY17", @"\\.\DISPLAY19"], identifier.Identified);
    }

    [Fact]
    public void IdentifiesSequentiallyForTheExactRequestedDurationAndDisposesBetweenPanels()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new SequencingIdentifier();
        var delay = new RecordingDelay(identifier);

        var result = new IdentificationService(hardware, identifier, delay).Identify(
            Config(), target: null, all: true, durationSeconds: 7, CancellationToken.None);

        Assert.Equal(3, result.Count);
        Assert.Equal([1, 2, 3], identifier.Ordinals);
        Assert.Equal([3, 3, 3], identifier.Totals);
        Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7)],
            delay.Durations);
        Assert.Equal(0, identifier.Active);
    }

    [Fact]
    public void ClassifiesAnUnavailableMarkerAsFailed()
    {
        var result = Service(FakeHardware.ThreeMonitorRig(),
            new FakeIdentifier(IdentificationMethod.Unavailable, "No desktop bounds")).Identify(
            Config(), "TopLeft", all: false, durationSeconds: 3, CancellationToken.None);

        var row = Assert.Single(result);
        Assert.Equal(IdentificationMethod.Unavailable, row.Method);
        Assert.Equal("Failed", row.Outcome);
        Assert.Equal("No desktop bounds", row.Detail);
    }

    [Fact]
    public void ClassifiesASuccessfullyRestoredBrightnessFallback()
    {
        var result = Service(FakeHardware.ThreeMonitorRig(),
            new FakeIdentifier(IdentificationMethod.BrightnessFallback, "restored")).Identify(
            Config(), "TopLeft", all: false, durationSeconds: 3, CancellationToken.None);

        var row = Assert.Single(result);
        Assert.Equal(IdentificationMethod.BrightnessFallback, row.Method);
        Assert.Equal("Restored", row.Outcome);
        Assert.Equal("restored", row.Detail);
    }

    [Fact]
    public void ContinuesAfterOneTargetFailsAndReportsTheFailure()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FailingFirstIdentifier();

        var result = Service(hardware, identifier).Identify(
            Config(), target: null, all: true, durationSeconds: 2, CancellationToken.None);

        Assert.Equal(["Failed", "Displayed", "Displayed"], result.Select(row => row.Outcome));
        Assert.Equal("overlay failed", result[0].Detail);
        Assert.Equal(3, identifier.Calls);
    }

    [Fact]
    public void FailedFallbackRestorationIsReportedAndDoesNotPreventLaterTargets()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new DisposeFailingFirstIdentifier();

        var result = Service(hardware, identifier).Identify(
            Config(), target: null, all: true, durationSeconds: 2, CancellationToken.None);

        Assert.Equal(IdentificationMethod.BrightnessFallback, result[0].Method);
        Assert.Equal("Failed", result[0].Outcome);
        Assert.Equal("restore failed", result[0].Detail);
        Assert.Equal(["Displayed", "Displayed"], result.Skip(1).Select(row => row.Outcome));
    }

    [Fact]
    public void CancellationDisposesTheActiveSessionAndPropagates()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var identifier = new FakeIdentifier();
        using var cancellation = new CancellationTokenSource();
        var delay = new CancellingDelay(cancellation);

        Assert.Throws<OperationCanceledException>(() =>
            new IdentificationService(hardware, identifier, delay).Identify(
                Config(), target: null, all: true, durationSeconds: 3,
                cancellation.Token));

        Assert.Equal(0, identifier.Active);
        Assert.Single(identifier.Identified);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public void RejectsInvalidDurationBeforeEnumerating(int durationSeconds)
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Assert.Throws<ArgumentOutOfRangeException>(() => Service(hardware, new FakeIdentifier()).Identify(
            Config(), "TopLeft", all: false, durationSeconds, CancellationToken.None));

        Assert.Equal(0, hardware.EnumerateCalls);
    }

    private static IdentificationService Service(IMonitorHardware hardware, IMonitorIdentifier identifier) =>
        new(hardware, identifier, new RecordingDelay());

    private static DdcMuxConfig Config() => new()
    {
        Monitors =
        [
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4" },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4" },
            new MonitorConfig { Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC" }
        ]
    };

    private sealed class RecordingDelay(SequencingIdentifier? identifier = null) : IIdentificationDelay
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

    private sealed class SequencingIdentifier : IMonitorIdentifier
    {
        public int Active { get; private set; }
        public List<int> Ordinals { get; } = [];
        public List<int> Totals { get; } = [];

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
        {
            Assert.Equal(0, Active);
            Active++;
            Ordinals.Add(ordinal);
            Totals.Add(total);
            return new Handle(this);
        }

        private sealed class Handle(SequencingIdentifier owner) : IDisposable, IIdentificationStatus, IIdentificationDetails
        {
            public bool IsActive => true;
            public IdentificationMethod Method => IdentificationMethod.Overlay;
            public string? Detail => null;
            public void Dispose() => owner.Active--;
        }
    }

    private sealed class FailingFirstIdentifier : IMonitorIdentifier
    {
        public int Calls { get; private set; }

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
        {
            Calls++;
            if (Calls == 1) throw new InvalidOperationException("overlay failed");
            return new ActiveHandle(IdentificationMethod.Overlay);
        }
    }

    private sealed class DisposeFailingFirstIdentifier : IMonitorIdentifier
    {
        private int _calls;

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total) =>
            ++_calls == 1
                ? new ActiveHandle(IdentificationMethod.BrightnessFallback,
                    onDispose: () => throw new InvalidOperationException("restore failed"))
                : new ActiveHandle(IdentificationMethod.Overlay);
    }

    private sealed class ActiveHandle(
        IdentificationMethod method,
        string? detail = null,
        Action? onDispose = null) : IDisposable, IIdentificationStatus, IIdentificationDetails
    {
        public bool IsActive => true;
        public IdentificationMethod Method => method;
        public string? Detail => detail;
        public void Dispose() => onDispose?.Invoke();
    }
}
