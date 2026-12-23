using DdcMux.Core;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

/// <summary>
/// Touches real DDC/CI. Reads are unrestricted; writes use BRIGHTNESS ONLY and always restore the
/// original value. Never write VCP 0x60 here - switching a panel away can strand a display, and a
/// target input with no live source auto-returns after ~10s.
/// </summary>
[Collection("DDC/CI hardware")]
public class DdcIntegrationTests
{
    private static string[] Displays() => Ccd.EnumeratePaths().Select(p => p.GdiName).ToArray();

    [MonitorHardwareFact]
    public void OpensAndClosesEveryDisplay()
    {
        var displays = Displays();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            displays,
            "Displays disappeared after test discovery.");

        foreach (var gdi in displays)
        {
            var handle = Ddc.Open(gdi);
            Assert.NotEqual(IntPtr.Zero, handle);
            Ddc.Close(handle);
        }
    }

    [MonitorHardwareFact]
    public void OpenIsReliableUnderRepetition()
    {
        // Measured ~1 in 60 failures before the retry was added, 0 in 360 after.
        var displays = Displays();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            displays,
            "Displays disappeared after test discovery.");

        var failures = 0;
        foreach (var gdi in displays)
            for (var i = 0; i < 120; i++)
            {
                var handle = Ddc.Open(gdi);
                if (handle == IntPtr.Zero) failures++; else Ddc.Close(handle);
            }

        Assert.Equal(0, failures);
    }

    [Fact]
    public void OpenRejectsUnknownAndEmptyNames()
    {
        Assert.Equal(IntPtr.Zero, Ddc.Open(@"\\.\DISPLAY99"));
        Assert.Equal(IntPtr.Zero, Ddc.Open(""));
        Assert.Equal(IntPtr.Zero, Ddc.Open("   "));
    }

    [MonitorHardwareFact]
    public void ReadingIsRepeatableAndStableForBrightness()
    {
        var displays = Displays();

        var handle = Ddc.Open(displays[0]);
        try
        {
            Assert.True(Ddc.TryGetVcp(handle, VcpCode.Brightness, out var first, out _));
            for (var i = 0; i < 5; i++)
            {
                Assert.True(Ddc.TryGetVcp(handle, VcpCode.Brightness, out var again, out _));
                Assert.Equal(first, again);
            }
        }
        finally { Ddc.Close(handle); }
    }

    [MonitorHardwareFact]
    public void WritesBrightnessAndRestoresIt()
    {
        var displays = Displays();

        var handle = Ddc.Open(displays[0]);
        try
        {
            Assert.True(Ddc.TryGetVcp(handle, VcpCode.Brightness, out var original, out var max));
            var target = BrightnessTestSafety.SelectTarget(original, max);

            BrightnessTestSafety.Run(
                original,
                exercise: () =>
                {
                    Assert.True(Ddc.TrySetVcp(handle, VcpCode.Brightness, target));
                    Assert.True(Ddc.TryGetVcp(handle, VcpCode.Brightness, out var readBack, out _));
                    Assert.Equal(target, readBack);   // brightness settles on the first read
                },
                tryRestore: () => Ddc.TrySetVcp(handle, VcpCode.Brightness, original),
                tryRead: () =>
                {
                    var ok = Ddc.TryGetVcp(handle, VcpCode.Brightness, out var restored, out _);
                    return (ok, restored);
                });
        }
        finally { Ddc.Close(handle); }
    }

    [Fact]
    public void OperationsOnAZeroHandleFailRatherThanThrow()
    {
        Assert.False(Ddc.TryGetVcp(IntPtr.Zero, VcpCode.Brightness, out _, out _));
        Assert.False(Ddc.TrySetVcp(IntPtr.Zero, VcpCode.Brightness, 50));
        Ddc.Close(IntPtr.Zero);   // must not throw
    }
}
