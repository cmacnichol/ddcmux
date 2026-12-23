using DdcMux.Core.Setup;

namespace DdcMux.Core.Tests;

[Collection("HardwareLock")]
public sealed class HardwareLockedIdentifierTests
{
    private static readonly SetupMonitor Monitor = new(
        new MonitorIdentity("SERIAL", "Panel", 1),
        @"\\.\DISPLAY1",
        Bounds: null,
        Primary: false,
        Inputs: [15u],
        CurrentInput: 15);

    [Fact]
    public void AcquiresImmediatelyBeforeCallingTheFallbackAndHoldsThroughDisposal()
    {
        var inner = new CallbackIdentifier(
            onIdentify: AssertLockedByAnotherThread,
            onDispose: AssertLockedByAnotherThread);

        using (new HardwareLockedIdentifier(inner, TimeSpan.FromSeconds(1))
                   .Identify(Monitor, ordinal: 1, total: 1))
        {
            AssertLockedByAnotherThread();
        }

        AssertUnlockedForAnotherThread();
    }

    [Fact]
    public void ReleasesTheLockWhenFallbackConstructionThrows()
    {
        var failure = new InvalidOperationException("fallback construction failed");
        var identifier = new HardwareLockedIdentifier(
            new ThrowingIdentifier(failure),
            TimeSpan.FromSeconds(1));

        var thrown = Assert.Throws<InvalidOperationException>(() =>
        {
            identifier.Identify(Monitor, ordinal: 1, total: 1);
        });

        Assert.Same(failure, thrown);
        AssertUnlockedForAnotherThread();
    }

    [Fact]
    public void ReleasesTheLockWhenFallbackDisposalThrows()
    {
        var failure = new InvalidOperationException("fallback disposal failed");
        var identifier = new HardwareLockedIdentifier(
            new CallbackIdentifier(onDispose: () => throw failure),
            TimeSpan.FromSeconds(1));
        var handle = identifier.Identify(Monitor, ordinal: 1, total: 1);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
        {
            handle.Dispose();
        });

        Assert.Same(failure, thrown);
        AssertUnlockedForAnotherThread();
    }

    [Fact]
    public void ReacquiresTheLockWhenAFailedRestoreIsRetried()
    {
        var attempt = 0;
        var identifier = new HardwareLockedIdentifier(
            new CallbackIdentifier(onDispose: () =>
            {
                AssertLockedByAnotherThread();
                if (++attempt == 1)
                    throw new InvalidOperationException("restore interrupted");
            }),
            TimeSpan.FromSeconds(1));
        var handle = identifier.Identify(Monitor, ordinal: 1, total: 1);

        Assert.Throws<InvalidOperationException>(() => handle.Dispose());
        AssertUnlockedForAnotherThread();

        handle.Dispose();

        Assert.Equal(2, attempt);
        AssertUnlockedForAnotherThread();
    }

    [Fact]
    public void PreservesTheFallbackStatusAndDetails()
    {
        var handle = new HardwareLockedIdentifier(
            new DetailedIdentifier(),
            TimeSpan.FromSeconds(1))
            .Identify(Monitor, ordinal: 1, total: 1);

        var status = Assert.IsAssignableFrom<IIdentificationStatus>(handle);
        var details = Assert.IsAssignableFrom<IIdentificationDetails>(handle);
        Assert.True(status.IsActive);
        Assert.Equal(IdentificationMethod.BrightnessFallback, details.Method);
        Assert.Equal("restoration pending", details.Detail);

        handle.Dispose();
        Assert.False(status.IsActive);
    }

    [Fact]
    public void DoesNotCallTheFallbackWhenAnotherProcessOwnsTheLock()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var held));
            using (held)
            {
                acquired.Set();
                release.Wait();
            }
        });
        owner.Start();
        acquired.Wait();

        try
        {
            var inner = new CallbackIdentifier();
            var handle = new HardwareLockedIdentifier(inner, TimeSpan.Zero)
                .Identify(Monitor, ordinal: 1, total: 1);

            Assert.False(Assert.IsAssignableFrom<IIdentificationStatus>(handle).IsActive);
            Assert.Equal(0, inner.IdentifyCalls);
            handle.Dispose();
        }
        finally
        {
            release.Set();
            owner.Join();
        }
    }

    private static void AssertLockedByAnotherThread() =>
        Assert.False(CanAcquireFromAnotherThread());

    private static void AssertUnlockedForAnotherThread() =>
        Assert.True(CanAcquireFromAnotherThread());

    private static bool CanAcquireFromAnotherThread()
    {
        var acquired = false;
        var thread = new Thread(() =>
        {
            acquired = HardwareLock.TryAcquire(TimeSpan.FromMilliseconds(100), out var handle);
            handle?.Dispose();
        });

        thread.Start();
        thread.Join();
        return acquired;
    }

    private sealed class CallbackIdentifier(
        Action? onIdentify = null,
        Action? onDispose = null) : IMonitorIdentifier
    {
        public int IdentifyCalls { get; private set; }

        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
        {
            IdentifyCalls++;
            onIdentify?.Invoke();
            return new CallbackHandle(onDispose);
        }
    }

    private sealed class CallbackHandle(Action? onDispose) : IDisposable
    {
        public void Dispose() => onDispose?.Invoke();
    }

    private sealed class ThrowingIdentifier(Exception failure) : IMonitorIdentifier
    {
        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total) => throw failure;
    }

    private sealed class DetailedIdentifier : IMonitorIdentifier
    {
        public IDisposable Identify(SetupMonitor monitor, int ordinal, int total) => new DetailedHandle();
    }

    private sealed class DetailedHandle : IDisposable, IIdentificationStatus, IIdentificationDetails
    {
        private bool _disposed;

        public bool IsActive => !_disposed;
        public IdentificationMethod Method => IdentificationMethod.BrightnessFallback;
        public string? Detail => "restoration pending";

        public void Dispose() => _disposed = true;
    }
}

[CollectionDefinition("HardwareLock", DisableParallelization = true)]
public sealed class HardwareLockCollection;
