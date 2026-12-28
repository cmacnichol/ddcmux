using System.Reflection;
using System.Runtime.InteropServices;

namespace DdcMux.Hardware.Tests;

public sealed class NativeLibraryPolicyTests
{
    /// <summary>Otherwise a DLL planted beside ddcmux.exe is loaded in place of the Windows one.</summary>
    [Fact]
    public void NativeImportsLoadOnlyFromSystem32()
    {
        var policy = typeof(Win32MonitorHardware).Assembly
            .GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();

        Assert.NotNull(policy);
        Assert.Equal(DllImportSearchPath.System32, policy.Paths);
    }
}
