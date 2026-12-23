using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware.Tests;

public class EdidRegistryTests
{
    [Fact]
    public void ParsesDescriptorSerialWhenPresent()
    {
        var edid = BuildEdid(numericSerial: 12345, descriptorSerial: "DEMO000001");
        Assert.Equal("DEMO000001", EdidRegistry.ExtractSerial(edid));
    }

    [Fact]
    public void FallsBackToNumericSerialAsDecimal()
    {
        // The two AOC panels on the reference machine have no descriptor string.
        var edid = BuildEdid(numericSerial: 1002, descriptorSerial: null);
        Assert.Equal("1002", EdidRegistry.ExtractSerial(edid));

        Assert.Equal("1001", EdidRegistry.ExtractSerial(BuildEdid(1001, null)));
    }

    [Fact]
    public void PrefersDescriptorOverNumeric()
    {
        var edid = BuildEdid(numericSerial: 999, descriptorSerial: "ABC123");
        Assert.Equal("ABC123", EdidRegistry.ExtractSerial(edid));
    }

    [Fact]
    public void TreatsAnEmptyOrWhitespaceDescriptorAsAbsent()
    {
        Assert.Equal("777", EdidRegistry.ExtractSerial(BuildEdid(777, "")));
        Assert.Equal("777", EdidRegistry.ExtractSerial(BuildEdid(777, "   ")));
    }

    [Fact]
    public void StopsDescriptorAtTheLineFeedTerminator()
    {
        var edid = BuildEdid(1, "ABC\nJUNK");
        Assert.Equal("ABC", EdidRegistry.ExtractSerial(edid));
    }

    [Fact]
    public void ReturnsEmptyForTruncatedOrNullEdid()
    {
        Assert.Equal("", EdidRegistry.ExtractSerial(null));
        Assert.Equal("", EdidRegistry.ExtractSerial(new byte[64]));
    }

    [Fact]
    public void UsesTheConnectedInstanceWhenAPreviousMonitorLeftAnEntryOnTheSamePort()
    {
        // A replaced AOC keeps its registry entry; the new Dell is on the same port, UID264.
        var registry = new Dictionary<(string, string), byte[]>
        {
            [("AOC2702", "7&1a2b3c4d&0&UID264")] = BuildEdid(1001, null),
            [("DEL4241", "7&1a2b3c4d&0&UID264")] = BuildEdid(1, "NEWDELL"),
            [("DEL4241", "7&1a2b3c4d&1&UID264")] = BuildEdid(2, "OTHERGPU")
        };

        var found = EdidRegistry.Find(
            @"\\?\DISPLAY#DEL4241#7&1a2b3c4d&0&UID264#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}",
            (hwid, instance) => registry.GetValueOrDefault((hwid, instance)));

        Assert.Equal("NEWDELL", found?.Serial);
        Assert.Equal("DEL4241", found?.Manufacturer);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"\\?\DISPLAY#AOC2702")]
    [InlineData(@"\\?\DISPLAY#MISSING#7&1&0&UID1#{guid}")]
    public void ReportsNoIdentityForAnUnusableOrUnknownDevicePath(string? devicePath)
        => Assert.Null(EdidRegistry.Find(devicePath, (_, _) => null));

    [AttachedEdidFact]
    public void ReadsTheLiveRegistryAndFindsUniqueSerialsForAttachedMonitors()
    {
        // Uniqueness also guards the rule that keeps migrated aliases matching live hardware.
        var serials = Ccd.EnumeratePaths()
            .Select(path => EdidRegistry.Find(path.DevicePath)?.Serial)
            .OfType<string>()
            .ToList();
        HardwareTestEnvironment.AssertExecutionSnapshotNotEmpty(
            serials,
            "Attached monitor EDID disappeared after test discovery.");

        Assert.All(serials, serial => Assert.False(string.IsNullOrWhiteSpace(serial)));
        Assert.Equal(serials.Count, serials.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>Builds a minimal but structurally valid 128-byte EDID block.</summary>
    private static byte[] BuildEdid(uint numericSerial, string? descriptorSerial)
    {
        var edid = new byte[128];

        // Bytes 12-15: 32-bit serial, little endian.
        edid[12] = (byte)(numericSerial & 0xFF);
        edid[13] = (byte)((numericSerial >> 8) & 0xFF);
        edid[14] = (byte)((numericSerial >> 16) & 0xFF);
        edid[15] = (byte)((numericSerial >> 24) & 0xFF);

        if (descriptorSerial is not null)
        {
            const int offset = 54;               // first 18-byte descriptor
            edid[offset + 0] = 0x00;
            edid[offset + 1] = 0x00;
            edid[offset + 2] = 0x00;
            edid[offset + 3] = 0xFF;             // serial-number descriptor tag
            edid[offset + 4] = 0x00;

            for (var i = 0; i < 13; i++)
            {
                var target = offset + 5 + i;
                edid[target] = i < descriptorSerial.Length ? (byte)descriptorSerial[i] : (byte)0x20;
            }
        }

        return edid;
    }
}
