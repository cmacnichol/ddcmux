using DdcMux.Core;

namespace DdcMux.Core.Tests;

public sealed class CapabilitiesParserTests
{
    // Verbatim from an AOC Q27G2G4 on the reference machine.
    private const string Aoc =
        "(prot(monitor)type(lcd)model(Q27G2G4)cmds(01 02 03 07 0C E3 F3)" +
        "vcp(02 04 05 08 0B 0C 10 12 14(01 04 05 06 08 0B) 16 18 1A 52 60(0F 11 12) " +
        "AC AE B2 B6 C0 C6 C8 C9 D6(01 04 05) DF E0 E1 E2 FF)" +
        "mswhql(1)asset_eep(40)mccs_ver(2.1))";

    [Fact]
    public void ReadsInputSelectValuesAsDecimal()
    {
        Assert.True(CapabilitiesParser.TryGetVcpValues(Aoc, VcpCode.InputSelect, out var values));

        // 0F 11 12 are hex in the capabilities string; the config speaks decimal.
        Assert.Equal([15u, 17u, 18u], values);
    }

    [Fact]
    public void DoesNotConfuseANestedValueListWithTheRequestedCode()
    {
        // 0x14 has its own value list immediately before 0x60's. Asking for 0x14 must not
        // return 0x60's values, and asking for 0x60 must not return 0x14's.
        Assert.True(CapabilitiesParser.TryGetVcpValues(Aoc, 0x14, out var colourPresets));
        Assert.Equal([1u, 4u, 5u, 6u, 8u, 11u], colourPresets);
    }

    [Fact]
    public void ReturnsFalseForACodeThatDeclaresNoValueList()
    {
        // 0x10 (brightness) is listed as supported but is continuous - it has no value set.
        Assert.False(CapabilitiesParser.TryGetVcpValues(Aoc, VcpCode.Brightness, out var values));
        Assert.Empty(values);
    }

    [Fact]
    public void ReturnsFalseForACodeThePanelDoesNotList()
    {
        Assert.False(CapabilitiesParser.TryGetVcpValues(Aoc, 0xD5, out var values));
        Assert.Empty(values);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("(prot(monitor)type(lcd))")]          // no vcp( section at all
    [InlineData("(vcp(60(0F 11 12)")]                  // truncated: unbalanced parentheses
    [InlineData("(vcp(60(ZZ))")]                       // non-hex value
    public void MalformedInputIsReportedRatherThanThrowing(string? capabilities)
    {
        Assert.False(CapabilitiesParser.TryGetVcpValues(capabilities, VcpCode.InputSelect, out var values));
        Assert.Empty(values);
    }

    [Fact]
    public void ToleratesLowercaseAndIrregularWhitespace()
    {
        const string messy = "(vcp( 10  60( 0f\t11\n12 ) ac ))";

        Assert.True(CapabilitiesParser.TryGetVcpValues(messy, VcpCode.InputSelect, out var values));
        Assert.Equal([15u, 17u, 18u], values);
    }

    [Fact]
    public void DeduplicatesAndSortsValues()
    {
        Assert.True(CapabilitiesParser.TryGetVcpValues("(vcp(60(12 0F 11 0F)))", VcpCode.InputSelect, out var values));
        Assert.Equal([15u, 17u, 18u], values);
    }
}
