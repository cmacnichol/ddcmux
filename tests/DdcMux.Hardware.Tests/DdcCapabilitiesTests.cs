using DdcMux.Core;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

/// <summary>
/// Touches real DDC/CI, READ ONLY. A capabilities request writes nothing to the panel, so there is
/// no restore step and no risk of stranding a display. It is slow - seconds per monitor - which is
/// exactly why production fetches it once, in setup only.
/// </summary>
[Collection("DDC/CI hardware")]
public class DdcCapabilitiesTests
{
    private static string[] Displays() => Ccd.EnumeratePaths().Select(p => p.GdiName).ToArray();

    [MonitorHardwareFact]
    public void EveryConnectedPanelReturnsAParseableCapabilitiesString()
    {
        var displays = Displays();

        var answered = 0;
        foreach (var gdi in displays)
        {
            var handle = Ddc.Open(gdi);
            if (handle == IntPtr.Zero) continue;

            try
            {
                if (!DdcCapabilities.TryGet(handle, out var capabilities)) continue;
                answered++;

                // ASCII, not UTF-16: a mis-marshalled reply is full of NUL or CJK characters.
                Assert.All(capabilities, c => Assert.InRange(c, ' ', '~'));
                Assert.StartsWith("(", capabilities.TrimStart());
                Assert.Contains("vcp(", capabilities, StringComparison.OrdinalIgnoreCase);
            }
            finally { Ddc.Close(handle); }
        }

        // At least one panel on any real rig answers; if none did, the interop is wrong.
        Assert.True(answered > 0, "No connected panel returned a capabilities string.");
    }

    [MonitorHardwareFact]
    public void InputSelectValuesParseOutOfTheRealReply()
    {
        var displays = Displays();

        var withInputs = 0;
        foreach (var gdi in displays)
        {
            var handle = Ddc.Open(gdi);
            if (handle == IntPtr.Zero) continue;

            try
            {
                if (!DdcCapabilities.TryGet(handle, out var capabilities)) continue;
                if (!CapabilitiesParser.TryGetVcpValues(capabilities, VcpCode.InputSelect, out var values))
                    continue;

                withInputs++;
                Assert.NotEmpty(values);
                Assert.All(values, v => Assert.InRange(v, 1u, 255u));
            }
            finally { Ddc.Close(handle); }
        }

        Assert.True(withInputs > 0, "No panel declared VCP 60 values in its capabilities string.");
    }

    [Fact]
    public void AZeroHandleIsReportedRatherThanThrowing()
    {
        Assert.False(DdcCapabilities.TryGet(IntPtr.Zero, out var capabilities));
        Assert.Equal("", capabilities);
    }
}
