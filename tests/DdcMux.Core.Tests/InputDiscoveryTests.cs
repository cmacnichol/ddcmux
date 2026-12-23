using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Core.Tests;

public sealed class InputDiscoveryTests
{
    private static VcpReading Input(uint current, uint maximum) =>
        new(VcpCode.InputSelect, Ok: true, current, maximum);

    private static VcpReading Unreadable() => new(VcpCode.InputSelect, Ok: false, 0, 0);

    [Fact]
    public void PrefersTheCapabilitiesString()
    {
        var result = InputDiscovery.Resolve("(vcp(60(0F 11 12)))", Input(current: 17, maximum: 18));

        Assert.Equal(InputEvidence.CapabilitiesString, result.Evidence);
        Assert.Equal([15u, 17u, 18u], result.Values);
    }

    [Fact]
    public void FallsBackToTheMaximumWhenCapabilitiesAreUnusable()
    {
        var result = InputDiscovery.Resolve(capabilities: null, Input(current: 17, maximum: 18));

        Assert.Equal(InputEvidence.MaximumValue, result.Evidence);
        Assert.Equal([15u, 16u, 17u, 18u], result.Values);
    }

    [Fact]
    public void TheMaximumRungExcludesValuesAbovePanelMaximum()
    {
        var result = InputDiscovery.Resolve(capabilities: null, Input(current: 15, maximum: 16));

        Assert.Equal(InputEvidence.MaximumValue, result.Evidence);
        Assert.Equal([15u, 16u], result.Values);
    }

    [Fact]
    public void TheCurrentInputIsAlwaysIncludedEvenWhenOutsideTheStandardSet()
    {
        // Whatever the panel reports right now is certainly valid: this PC is on it.
        var result = InputDiscovery.Resolve(capabilities: null, Input(current: 27, maximum: 30));

        Assert.Contains(27u, result.Values);
    }

    [Fact]
    public void FallsBackToTheStandardSetWhenTheMaximumIsUseless()
    {
        var result = InputDiscovery.Resolve(capabilities: null, Input(current: 17, maximum: 0));

        Assert.Equal(InputEvidence.StandardSet, result.Evidence);
        Assert.Equal([15u, 16u, 17u, 18u], result.Values);
    }

    [Fact]
    public void AnUnreadablePanelYieldsTheStandardSetWithNoEvidence()
    {
        // A panel that does not answer is not a panel with no inputs. The wizard still offers
        // the standard set so the user can enter what they know by hand.
        var result = InputDiscovery.Resolve(capabilities: null, Unreadable());

        Assert.Equal(InputEvidence.None, result.Evidence);
        Assert.Equal([15u, 16u, 17u, 18u], result.Values);
    }

    [Fact]
    public void ACapabilitiesStringWithoutInputSelectFallsThrough()
    {
        var result = InputDiscovery.Resolve("(vcp(10 12 14(01 04)))", Input(current: 17, maximum: 18));

        Assert.Equal(InputEvidence.MaximumValue, result.Evidence);
    }

    [Theory]
    [InlineData(1u, "VGA 1")]
    [InlineData(3u, "DVI 1")]
    [InlineData(4u, "DVI 2")]
    [InlineData(15u, "DP 1")]
    [InlineData(16u, "DP 2")]
    [InlineData(17u, "HDMI 1")]
    [InlineData(18u, "HDMI 2")]
    public void NamesTheConventionalMccsInputs(uint value, string expected)
    {
        Assert.Equal(expected, InputCatalog.NameFor(value));
    }

    [Fact]
    public void NamesAnUnknownInputByItsNumber()
    {
        Assert.Equal("Input 27", InputCatalog.NameFor(27));
    }
}
