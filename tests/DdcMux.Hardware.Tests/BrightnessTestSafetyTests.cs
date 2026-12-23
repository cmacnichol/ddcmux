namespace DdcMux.Hardware.Tests;

public class BrightnessTestSafetyTests
{
    [Fact]
    public void RestoresAndVerifiesWhenExerciseThrowsWhilePreservingOriginalFailure()
    {
        var originalFailure = new InvalidOperationException("original assertion failure");
        var restoreCalls = 0;
        var readCalls = 0;

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            BrightnessTestSafety.Run(
                original: 40,
                exercise: () => throw originalFailure,
                tryRestore: () =>
                {
                    restoreCalls++;
                    return true;
                },
                tryRead: () =>
                {
                    readCalls++;
                    return (Ok: true, Current: 40u);
                }));

        Assert.Same(originalFailure, thrown);
        Assert.Equal(1, restoreCalls);
        Assert.Equal(1, readCalls);
    }

    [Fact]
    public void RetriesRestorationUntilTheOriginalValueIsVerified()
    {
        var restoreCalls = 0;
        var readCalls = 0;

        BrightnessTestSafety.Run(
            original: 40,
            exercise: () => { },
            tryRestore: () =>
            {
                restoreCalls++;
                return true;
            },
            tryRead: () =>
            {
                readCalls++;
                return (Ok: true, Current: readCalls >= 3 ? 40u : 30u);
            });

        Assert.Equal(3, restoreCalls);
        Assert.Equal(3, readCalls);
    }

    [Fact]
    public void PreservesOriginalFailureWhenEveryRestorationAttemptThrows()
    {
        var originalFailure = new InvalidOperationException("original assertion failure");
        var restoreCalls = 0;

        var thrown = Record.Exception(() =>
            BrightnessTestSafety.Run(
                original: 40,
                exercise: () => throw originalFailure,
                tryRestore: () =>
                {
                    restoreCalls++;
                    throw new ApplicationException("transient DDC failure");
                },
                tryRead: () => throw new InvalidOperationException("read must not run")));

        Assert.Same(originalFailure, thrown);
        Assert.Equal(3, restoreCalls);
    }

    [Fact]
    public void ClampsAnIncreasedTemporaryBrightnessToTheReportedMaximum()
    {
        Assert.Equal(15u, BrightnessTestSafety.SelectTarget(current: 10, maximum: 15));
    }
}
