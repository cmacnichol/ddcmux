using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

/// <summary>
/// Exercises real Win32 display enumeration. Read-only - nothing here writes to a monitor.
/// Skips cleanly when no displays are attached so headless CI does not fail spuriously.
/// </summary>
public class CcdIntegrationTests
{
    [NonWindowsFact]
    public void PublicInteropEntrypointsDoNotRequireUser32OnNonWindows()
    {
        Assert.Empty(Ccd.EnumeratePaths());
        Assert.Empty(MonitorEnum.EnumerateScreens());
        Assert.Equal(IntPtr.Zero, MonitorEnum.FindHMonitor(@"\\.\DISPLAY99"));
    }

    [MonitorHardwareFact]
    public void EnumeratesAtLeastOneActivePath()
    {
        var paths = Ccd.EnumeratePaths();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            paths,
            "Display paths disappeared after test discovery.");

        Assert.All(paths, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.GdiName));
            Assert.StartsWith(@"\\.\DISPLAY", p.GdiName);
            Assert.True(p.Uid > 0, "a monitor device path should carry a UID");
            Assert.False(string.IsNullOrWhiteSpace(p.Hwid));
        });
    }

    [MonitorHardwareFact]
    public void ProducesNoEmptyOrDuplicateGdiNames()
    {
        var names = Ccd.EnumeratePaths().Select(p => p.GdiName).ToList();
        Assert.DoesNotContain("", names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [MonitorHardwareFact]
    public void EnumerationIsStableAcrossRepeatedCalls()
    {
        // The collected-delegate bug showed up as an intermittent phantom path, so repeat enough
        // times to catch a non-deterministic count.
        var first = Ccd.EnumeratePaths().Length;
        for (var i = 0; i < 40; i++)
            Assert.Equal(first, Ccd.EnumeratePaths().Length);
    }

    [MonitorHardwareFact]
    public void EveryPathHasMatchingScreenGeometry()
    {
        var screens = MonitorEnum.EnumerateScreens();
        var paths = Ccd.EnumeratePaths();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            paths,
            "Display paths disappeared after test discovery.");

        foreach (var path in paths)
        {
            var screen = screens.SingleOrDefault(s =>
                string.Equals(s.GdiName, path.GdiName, StringComparison.OrdinalIgnoreCase));

            Assert.False(string.IsNullOrEmpty(screen.GdiName),
                $"no screen geometry for {path.GdiName}");
            Assert.True(screen.Bounds.Width > 0 && screen.Bounds.Height > 0);
        }
    }

    [MonitorHardwareFact]
    public void ExactlyOneScreenIsPrimary()
    {
        Assert.Equal(1, MonitorEnum.EnumerateScreens().Count(s => s.Primary));
    }

    [MonitorHardwareFact]
    public void FindsAnHMonitorForEveryGdiName()
    {
        var paths = Ccd.EnumeratePaths();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            paths,
            "Display paths disappeared after test discovery.");

        foreach (var path in paths)
            Assert.NotEqual(IntPtr.Zero, MonitorEnum.FindHMonitor(path.GdiName));
    }

    [WindowsFact]
    public void FindHMonitorRejectsUnknownAndEmptyNames()
    {
        Assert.Equal(IntPtr.Zero, MonitorEnum.FindHMonitor(@"\\.\DISPLAY99"));
        Assert.Equal(IntPtr.Zero, MonitorEnum.FindHMonitor(""));
        Assert.Equal(IntPtr.Zero, MonitorEnum.FindHMonitor("   "));
    }

    [MonitorHardwareFact]
    public void FindHMonitorIsStableUnderRepetition()
    {
        // Directly targets the delegate-lifetime bug: 200 lookups, zero failures.
        var name = Ccd.EnumeratePaths()[0].GdiName;
        for (var i = 0; i < 200; i++)
            Assert.NotEqual(IntPtr.Zero, MonitorEnum.FindHMonitor(name));
    }
}
