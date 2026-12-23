namespace DdcMux.Core.Tests;

public class SettleProfileTests
{
    [Fact]
    public void InputSelectGetsHeadroomOverTheWorstObservedRead()
    {
        var w = SettleProfile.For(VcpCode.InputSelect);

        // Worst measured first-correct-read was 889ms; budget must clear it comfortably...
        Assert.True(w.PollBudgetMs >= 1500, $"budget {w.PollBudgetMs}ms is too tight for 889ms observed");
        // ...but stay well below the ~10s auto-return, or a bounce gets mistaken for a slow switch.
        Assert.True(w.PollBudgetMs <= 4000, $"budget {w.PollBudgetMs}ms approaches the auto-return window");
    }

    [Fact]
    public void BrightnessGetsAMuchSmallerBudgetThanInputSelect()
    {
        var brightness = SettleProfile.For(VcpCode.Brightness);
        var input = SettleProfile.For(VcpCode.InputSelect);

        Assert.True(brightness.PollBudgetMs < input.PollBudgetMs,
            "a global settle constant would be wrong for both codes");
        Assert.True(brightness.PollBudgetMs >= 150, "must allow at least a couple of ~61ms reads");
    }

    [Fact]
    public void UnknownCodesGetTheConservativeDefault()
    {
        var unknown = SettleProfile.For(0xAC);
        var brightness = SettleProfile.For(VcpCode.Brightness);
        Assert.Equal(brightness.PollBudgetMs, unknown.PollBudgetMs);
    }

    [Fact]
    public void PollIntervalIsZeroBecauseAReadIsTheWait()
    {
        // A DDC read costs ~61ms, so sleeping between polls only adds latency.
        Assert.Equal(0, SettleProfile.For(VcpCode.InputSelect).MinPollIntervalMs);
    }

    [Fact]
    public void EveryWindowExplainsItself()
    {
        foreach (var code in new byte[] { VcpCode.InputSelect, VcpCode.Brightness, 0xAC })
            Assert.False(string.IsNullOrWhiteSpace(SettleProfile.For(code).Rationale));
    }
}
