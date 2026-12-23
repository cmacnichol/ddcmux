using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "This test requires Windows.";
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class NonWindowsFactAttribute : FactAttribute
{
    public NonWindowsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "This test applies only to non-Windows platforms.";
    }
}

/// <summary>Runs against physical monitors, so it needs the explicit hardware opt-in.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MonitorHardwareFactAttribute : FactAttribute
{
    public MonitorHardwareFactAttribute()
        : this(
            Environment.GetEnvironmentVariable,
            static () => HardwareTestEnvironment.HasActiveDisplays)
    {
    }

    internal MonitorHardwareFactAttribute(
        Func<string, string?> readEnvironmentVariable,
        Func<bool> isAvailable)
    {
        Skip = HardwareTestEnvironment.SkipReason(
            readEnvironmentVariable,
            isAvailable,
            "No active monitor hardware is available.");
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class AttachedEdidFactAttribute : FactAttribute
{
    public AttachedEdidFactAttribute()
    {
        if (!HardwareTestEnvironment.HasAttachedEdid)
            Skip = "No attached monitor EDID is available.";
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class InteractiveDesktopFactAttribute : FactAttribute
{
    public InteractiveDesktopFactAttribute()
    {
        if (!HardwareTestEnvironment.HasInteractiveDesktop)
            Skip = "No interactive Windows desktop is available.";
    }
}

/// <summary>Changes a physical monitor's brightness, so it needs the explicit hardware opt-in.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BrightnessHardwareFactAttribute : FactAttribute
{
    public BrightnessHardwareFactAttribute()
        : this(
            Environment.GetEnvironmentVariable,
            static () => HardwareTestEnvironment.HasExercisableBrightness)
    {
    }

    internal BrightnessHardwareFactAttribute(
        Func<string, string?> readEnvironmentVariable,
        Func<bool> isAvailable)
    {
        Skip = HardwareTestEnvironment.SkipReason(
            readEnvironmentVariable,
            isAvailable,
            "No connected monitor has a safe brightness exercise.");
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class VcpCharacterizationFactAttribute : FactAttribute
{
    public const string HardwareOptInEnvironmentVariable =
        HardwareTestEnvironment.OptInEnvironmentVariable;

    public VcpCharacterizationFactAttribute()
        : this(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable)
    {
    }

    internal VcpCharacterizationFactAttribute(
        bool isWindows,
        Func<string, string?> readEnvironmentVariable)
    {
        if (!isWindows)
        {
            Skip = "VCP characterization requires Windows and an approved monitor test rig.";
            return;
        }

        if (!HardwareTestEnvironment.IsOptedIn(readEnvironmentVariable))
        {
            Skip = HardwareTestEnvironment.OptInSkipReason;
            return;
        }

        var missing = new[]
        {
            VcpCharacterizationSafety.SerialEnvironmentVariable,
            VcpCharacterizationSafety.SettingEnvironmentVariable,
            VcpCharacterizationSafety.AlternateEnvironmentVariable
        }.Where(name => string.IsNullOrWhiteSpace(readEnvironmentVariable(name))).ToArray();

        if (missing.Length > 0)
            Skip = "VCP characterization requires explicit command arguments: " +
                   string.Join(", ", missing) + ".";
    }
}

internal static class HardwareTestEnvironment
{
    public const string OptInEnvironmentVariable = "DDCMUX_RUN_HARDWARE_TESTS";
    public const string OptInSkipReason =
        $"Set {OptInEnvironmentVariable}=1 only for an approved hardware-test run.";

    private static readonly Lazy<bool> ActiveDisplays = new(ProbeActiveDisplays);
    private static readonly Lazy<bool> AttachedEdid = new(ProbeAttachedEdid);
    private static readonly Lazy<bool> InteractiveDesktop = new(ProbeInteractiveDesktop);
    private static readonly Lazy<bool> ExercisableBrightness = new(ProbeExercisableBrightness);

    public static bool HasActiveDisplays => ActiveDisplays.Value;
    public static bool HasAttachedEdid => AttachedEdid.Value;
    public static bool HasInteractiveDesktop => InteractiveDesktop.Value;
    public static bool HasExercisableBrightness => ExercisableBrightness.Value;

    public static bool IsOptedIn(Func<string, string?> readEnvironmentVariable) =>
        string.Equals(readEnvironmentVariable(OptInEnvironmentVariable), "1", StringComparison.Ordinal);

    /// <summary>
    /// Why a physical-monitor test must be skipped, or null to run it. The opt-in is checked first
    /// because probing availability can itself send DDC/CI traffic, and xUnit constructs these
    /// attributes during discovery even for tests that a filter excludes.
    /// </summary>
    public static string? SkipReason(
        Func<string, string?> readEnvironmentVariable,
        Func<bool> isAvailable,
        string unavailableReason)
    {
        if (!IsOptedIn(readEnvironmentVariable)) return OptInSkipReason;
        return isAvailable() ? null : unavailableReason;
    }

    public static void AssertExecutionSnapshotNotEmpty<T>(
        IReadOnlyCollection<T> snapshot,
        string detail) =>
        Assert.True(snapshot.Count > 0, detail);

    public static bool TryFindExercisableBrightness(
        IMonitorHardware hardware,
        out DiscoveredMonitor monitor,
        out VcpReading reading)
    {
        Exception? firstFailure = null;
        foreach (var candidate in hardware.Enumerate())
        {
            try
            {
                if (!FreshMonitorLocator.TryResolveMonitor(
                        hardware,
                        candidate.Identity,
                        out var fresh))
                {
                    continue;
                }

                var candidateReading = hardware.Read(fresh.Ref, VcpCode.Brightness);
                if (!BrightnessFlashIdentifier.TrySelectSafeTarget(
                        candidateReading,
                        out _))
                    continue;

                monitor = fresh;
                reading = candidateReading;
                return true;
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }

        if (firstFailure is not null)
        {
            throw new InvalidOperationException(
                "Brightness availability could not be determined.",
                firstFailure);
        }

        monitor = null!;
        reading = default;
        return false;
    }

    private static bool ProbeActiveDisplays()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try { return Ccd.EnumeratePaths().Length > 0; }
        catch { return true; } // Run the test so a genuine interop failure remains visible.
    }

    private static bool ProbeAttachedEdid()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try { return Ccd.EnumeratePaths().Any(path => EdidRegistry.Find(path.DevicePath) is not null); }
        catch { return true; }
    }

    private static bool ProbeInteractiveDesktop()
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive)
            return false;

        try { return MonitorEnum.EnumerateScreens().Length > 0; }
        catch { return true; }
    }

    private static bool ProbeExercisableBrightness()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var hardware = new Win32MonitorHardware();
            return TryFindExercisableBrightness(hardware, out _, out _);
        }
        catch
        {
            return true;
        }
    }
}
