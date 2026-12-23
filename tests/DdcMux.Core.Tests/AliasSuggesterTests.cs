using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Core.Tests;

public sealed class AliasSuggesterTests
{
    private static DiscoveredMonitor At(string serial, int left, int top, int w, int h, bool primary = false) =>
        new(new MonitorIdentity(serial, "Panel", 0), $@"\\.\DISPLAY{serial}", "Panel",
            $@"\\?\DISPLAY#FAKE#{serial}", new ScreenBounds(left, top, w, h), primary);

    private static DiscoveredMonitor NoBounds(string serial) =>
        new(new MonitorIdentity(serial, "Panel", 0), $@"\\.\DISPLAY{serial}", "Panel",
            $@"\\?\DISPLAY#FAKE#{serial}", null, false);

    /// <summary>The reference machine: two 1080p panels above a 6144-wide primary.</summary>
    private static IReadOnlyList<DiscoveredMonitor> ReferenceRig() =>
    [
        At("DEMO000001", 0, 0, 6144, 1728, primary: true),
        At("1002", 1640, -1080, 1920, 1080),
        At("1001", 3570, -1080, 1920, 1080),
    ];

    [Fact]
    public void WalksTopRowLeftToRightThenTheRowBelow()
    {
        var ordered = AliasSuggester.DesktopOrder(ReferenceRig());

        Assert.Equal(["1002", "1001", "DEMO000001"], ordered.Select(m => m.Identity.EdidSerial));
    }

    [Fact]
    public void SuggestsPositionalNamesForTheReferenceRig()
    {
        var ordered = AliasSuggester.DesktopOrder(ReferenceRig());

        Assert.Equal(["TopLeft", "TopRight", "Main"], AliasSuggester.Suggest(ordered));
    }

    [Fact]
    public void ASingleRowGetsHorizontalNamesWithNoVerticalPrefix()
    {
        IReadOnlyList<DiscoveredMonitor> row =
        [
            At("a", 0, 0, 1920, 1080),
            At("b", 1920, 0, 1920, 1080),
            At("c", 3840, 0, 1920, 1080),
        ];

        Assert.Equal(["Left", "Center", "Right"], AliasSuggester.Suggest(AliasSuggester.DesktopOrder(row)));
    }

    [Fact]
    public void ThePrimaryIsAlwaysCalledMain()
    {
        IReadOnlyList<DiscoveredMonitor> row =
        [
            At("a", 0, 0, 1920, 1080, primary: true),
            At("b", 1920, 0, 1920, 1080),
        ];

        Assert.Equal(["Main", "Right"], AliasSuggester.Suggest(AliasSuggester.DesktopOrder(row)));
    }

    [Fact]
    public void ASoleMonitorIsCalledMainEvenWhenNotFlaggedPrimary()
    {
        Assert.Equal(["Main"], AliasSuggester.Suggest([At("a", 0, 0, 1920, 1080)]));
    }

    [Fact]
    public void ASoleMonitorWithoutBoundsIsCalledMain()
    {
        Assert.Equal(["Main"], AliasSuggester.Suggest([NoBounds("a")]));
    }

    [Fact]
    public void RowsAreGroupedByVerticalOverlapNotExactTop()
    {
        // Panels of different heights side by side are one row even though their tops differ by
        // 200px. Sorting on Top alone would split them and produce nonsense names.
        IReadOnlyList<DiscoveredMonitor> uneven =
        [
            At("tall", 1920, -200, 1920, 1280),
            At("short", 0, 0, 1920, 1080),
        ];

        Assert.Equal(["Left", "Right"], AliasSuggester.Suggest(AliasSuggester.DesktopOrder(uneven)));
    }

    [Fact]
    public void MonitorsWithoutBoundsSortLastAndAreNamedByOrdinal()
    {
        IReadOnlyList<DiscoveredMonitor> mixed =
        [
            NoBounds("y"),
            At("a", 0, 0, 1920, 1080, primary: true),
            NoBounds("x"),
        ];

        var ordered = AliasSuggester.DesktopOrder(mixed);

        Assert.Equal(["a", "y", "x"], ordered.Select(m => m.Identity.EdidSerial));
        Assert.Equal(["Main", "Monitor2", "Monitor3"], AliasSuggester.Suggest(ordered));
    }

    [Fact]
    public void DuplicateSuggestionsAreDisambiguatedWithASuffix()
    {
        // Two panels stacked at the same origin: both would be named the same.
        IReadOnlyList<DiscoveredMonitor> stacked = [At("a", 0, 0, 1920, 1080), At("b", 0, 0, 1920, 1080)];

        var suggested = AliasSuggester.Suggest(AliasSuggester.DesktopOrder(stacked));

        Assert.Equal(suggested.Count, suggested.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(suggested, name => Assert.False(string.IsNullOrWhiteSpace(name)));
    }

    [Fact]
    public void AnEmptyRigSuggestsNothing()
    {
        Assert.Empty(AliasSuggester.DesktopOrder([]));
        Assert.Empty(AliasSuggester.Suggest([]));
    }
}
