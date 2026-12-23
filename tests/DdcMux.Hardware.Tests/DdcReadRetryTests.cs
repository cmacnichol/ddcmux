using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

public sealed class DdcReadRetryTests
{
    private const int UnsupportedVcp = unchecked((int)0xC0262584);

    [Fact]
    public void ReturnsTheFirstSuccessfulReadingWithoutRetry()
    {
        var calls = 0;

        var result = DdcReadRetry.Execute(() =>
        {
            calls++;
            return new DdcReadAttempt(true, 0, 15, 18);
        });

        Assert.Equal(1, calls);
        Assert.Equal(new DdcReadAttempt(true, 0, 15, 18), result);
    }

    [Fact]
    public void RetriesInvalidDataOnceAndReturnsTheRecoveredReading()
    {
        var calls = 0;

        var result = DdcReadRetry.Execute(() =>
            ++calls == 1
                ? new DdcReadAttempt(false, DdcReadRetry.InvalidData, 0, 0)
                : new DdcReadAttempt(true, 0, 17, 18));

        Assert.Equal(2, calls);
        Assert.Equal(new DdcReadAttempt(true, 0, 17, 18), result);
    }

    [Fact]
    public void StopsAfterTwoInvalidDataReplies()
    {
        var calls = 0;

        var result = DdcReadRetry.Execute(() =>
        {
            calls++;
            return new DdcReadAttempt(false, DdcReadRetry.InvalidData, 0, 0);
        });

        Assert.Equal(2, calls);
        Assert.False(result.Ok);
        Assert.Equal(DdcReadRetry.InvalidData, result.Error);
    }

    [Fact]
    public void DoesNotRetryANonTransientNativeError()
    {
        var calls = 0;

        var result = DdcReadRetry.Execute(() =>
        {
            calls++;
            return new DdcReadAttempt(false, UnsupportedVcp, 0, 0);
        });

        Assert.Equal(1, calls);
        Assert.False(result.Ok);
        Assert.Equal(UnsupportedVcp, result.Error);
    }
}
