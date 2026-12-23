namespace DdcMux.Core.Tests;

public class HardwareLockTests
{
    [Fact]
    public void AcquiresWhenUncontended()
    {
        Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var handle));
        using (handle) Assert.NotNull(handle);
    }

    [Fact]
    public void SecondAcquisitionFailsWhileTheFirstIsHeld()
    {
        Assert.True(HardwareLock.TryAcquire(TimeSpan.Zero, out var first));
        using (first)
        {
            // A second waiter must not get in - that is the whole point.
            var acquired = false;
            var thread = new Thread(() =>
                acquired = HardwareLock.TryAcquire(TimeSpan.FromMilliseconds(50), out var second)
                           && second is not null);
            thread.Start();
            thread.Join();

            Assert.False(acquired);
        }
    }

    [Fact]
    public void ReleasesOnDispose()
    {
        Assert.True(HardwareLock.TryAcquire(TimeSpan.Zero, out var first));
        first!.Dispose();

        var reacquired = false;
        var thread = new Thread(() =>
        {
            reacquired = HardwareLock.TryAcquire(TimeSpan.FromMilliseconds(200), out var second);
            second?.Dispose();
        });
        thread.Start();
        thread.Join();

        Assert.True(reacquired);
    }

    [Fact]
    public void MutexNameIsGlobalSoItSpansSessions()
    {
        // Local\ would only cover one terminal-services session; a second sign-in could still race.
        Assert.StartsWith(@"Global\", HardwareLock.MutexName);
        Assert.Contains("ddcmux", HardwareLock.MutexName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisposingTwiceIsHarmless()
    {
        Assert.True(HardwareLock.TryAcquire(TimeSpan.Zero, out var handle));
        handle!.Dispose();
        handle.Dispose();   // must not throw
    }

    [Fact]
    public void DisposeFromANonOwnerThreadThrowsAndLeavesTheOwnerAbleToRelease()
    {
        using var acquired = new ManualResetEventSlim();
        using var releaseOwner = new ManualResetEventSlim();
        HardwareLock? handle = null;

        var owner = new Thread(() =>
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out handle));
            acquired.Set();
            releaseOwner.Wait();
            handle!.Dispose();
        });
        owner.Start();
        acquired.Wait();

        var exception = Record.Exception(() => handle!.Dispose());

        releaseOwner.Set();
        owner.Join();

        Assert.IsType<InvalidOperationException>(exception);
        Assert.True(HardwareLock.TryAcquire(TimeSpan.Zero, out var reacquired));
        reacquired!.Dispose();
    }

    [Fact]
    public void AMutexThisUserMayNotOpenIsReportedAsContentionInsteadOfThrowing()
    {
        if (!OperatingSystem.IsWindows()) return;

        var name = $@"Global\ddcmux-test-{Guid.NewGuid():N}";
        using (CreateMutexOnlySystemMayOpen(name))
        {
            Assert.False(HardwareLock.TryAcquire(name, TimeSpan.FromMilliseconds(120), out var denied));
            Assert.Null(denied);
        }

        Assert.True(HardwareLock.TryAcquire(name, TimeSpan.Zero, out var handle));
        handle!.Dispose();
    }

    [Fact]
    public void WaitsForAnInaccessibleMutexToDisappear()
    {
        if (!OperatingSystem.IsWindows()) return;

        var name = $@"Global\ddcmux-test-{Guid.NewGuid():N}";
        var blocker = CreateMutexOnlySystemMayOpen(name);
        using var release = new Timer(_ => blocker.Dispose(), null, 150, Timeout.Infinite);

        Assert.True(HardwareLock.TryAcquire(name, TimeSpan.FromSeconds(5), out var handle));
        handle!.Dispose();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Mutex CreateMutexOnlySystemMayOpen(string name)
    {
        var security = new System.Security.AccessControl.MutexSecurity();
        security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
            new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
            System.Security.AccessControl.MutexRights.FullControl,
            System.Security.AccessControl.AccessControlType.Allow));
        return MutexAcl.Create(initiallyOwned: false, name, out _, security);
    }
}
