namespace DdcMux.Core.Tests;

public class VcpCodeTests
{
    [Theory]
    [InlineData("60", 0x60)]
    [InlineData("10", 0x10)]
    [InlineData("D6", 0xD6)]
    [InlineData("d6", 0xD6)]
    [InlineData("0", 0x00)]
    [InlineData("06", 0x06)]
    [InlineData("FF", 0xFF)]
    [InlineData(" 60 ", 0x60)]
    public void ParsesHex(string text, byte expected)
        => Assert.Equal(expected, VcpCode.Parse(text));

    [Theory]
    [InlineData("0x60")]
    [InlineData("GG")]
    [InlineData("100")]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsInvalid(string text)
        => Assert.Throws<FormatException>(() => VcpCode.Parse(text));

    [Fact]
    public void RejectsNull()
        => Assert.Throws<FormatException>(() => VcpCode.Parse(null!));

    [Theory]
    [InlineData(0x60, "60")]
    [InlineData(0x06, "06")]
    [InlineData(0xD6, "D6")]
    public void FormatsAsTwoUpperHexDigits(byte code, string expected)
        => Assert.Equal(expected, VcpCode.Format(code));

    [Fact]
    public void RoundTripsEveryByte()
    {
        for (int i = 0; i <= 0xFF; i++)
            Assert.Equal((byte)i, VcpCode.Parse(VcpCode.Format((byte)i)));
    }

    [Fact]
    public void TryParseDoesNotThrow()
    {
        Assert.False(VcpCode.TryParse("nope", out _));
        Assert.True(VcpCode.TryParse("60", out var code));
        Assert.Equal(0x60, code);
    }

    [Fact]
    public void ConstantsMatchMccs()
    {
        Assert.Equal(0x60, VcpCode.InputSelect);
        Assert.Equal(0x10, VcpCode.Brightness);
    }
}
