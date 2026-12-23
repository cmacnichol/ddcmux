namespace DdcMux.Core.Tests;

public class VcpSettingCatalogTests
{
    [Fact]
    public void FindsCanonicalSettingsByCaseInsensitiveFriendlyNameAndCode()
    {
        Assert.True(VcpSettingCatalog.TryGet("BRIGHTNESS", out var byName));
        Assert.True(VcpSettingCatalog.TryGet(0x10, out var byCode));

        Assert.Equal("brightness", byName.Name);
        Assert.Same(byName, byCode);
        Assert.False(VcpSettingCatalog.TryGet("10", out _));
        Assert.False(VcpSettingCatalog.TryGet(0xFF, out _));
    }

    [Fact]
    public void KeepsTheSafeCatalogInStableFriendlyNameOrderWithUniqueNamesAndCodes()
    {
        var names = VcpSettingCatalog.All.Select(setting => setting.Name).ToArray();
        var codes = VcpSettingCatalog.All.Select(setting => setting.Code).ToArray();

        Assert.Equal(
            ["brightness", "contrast", "color-preset", "red-gain", "green-gain", "blue-gain",
             "input-select", "volume", "mute", "power"],
            names);
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(codes.Length, codes.Distinct().Count());
    }

    [Fact]
    public void ExposesOnlyTheCharacterizedBrightnessWriteOperationsAndSettlePolicy()
    {
        var brightness = VcpSettingCatalog.Require("brightness");

        Assert.Equal(0x10, brightness.Code);
        Assert.Equal(VcpValueKind.Continuous, brightness.Kind);
        Assert.Equal(VcpSafetyClass.UserSetting, brightness.SafetyClass);
        Assert.Equal(SnapshotImportPolicy.Default, brightness.ImportPolicy);
        Assert.True(brightness.WriteEnabled);
        Assert.NotNull(brightness.Settle);
        Assert.Equal(300, brightness.Settle.PollBudgetMs);
        Assert.True(brightness.AllowedOperations.SetEquals(
            [ManagedVcpOperation.Inspect, ManagedVcpOperation.Adjust, ManagedVcpOperation.Cycle,
             ManagedVcpOperation.Profile, ManagedVcpOperation.Snapshot]));
    }

    [Fact]
    public void KeepsUncharacterizedUserSettingsReadOnlyWithoutSettlePolicies()
    {
        foreach (var name in new[]
                 { "contrast", "color-preset", "red-gain", "green-gain", "blue-gain", "volume", "mute" })
        {
            var setting = VcpSettingCatalog.Require(name);

            Assert.False(setting.WriteEnabled, name);
            Assert.Null(setting.Settle);
            Assert.Equal(VcpSafetyClass.UserSetting, setting.SafetyClass);
            Assert.Equal(SnapshotImportPolicy.Default, setting.ImportPolicy);
            Assert.True(setting.AllowedOperations.SetEquals(
                [ManagedVcpOperation.Inspect, ManagedVcpOperation.Snapshot]), name);
        }
    }

    [Fact]
    public void KeepsInputSelectOutsideGenericWritesAndRequiresExplicitSnapshotImportOptIn()
    {
        var input = VcpSettingCatalog.Require("input-select");

        Assert.Equal(0x60, input.Code);
        Assert.Equal(VcpValueKind.Discrete, input.Kind);
        Assert.Equal(VcpSafetyClass.InputSelection, input.SafetyClass);
        Assert.Equal(SnapshotImportPolicy.ExplicitInputOptIn, input.ImportPolicy);
        Assert.False(input.WriteEnabled);
        Assert.Null(input.Settle);
        Assert.True(input.AllowedOperations.SetEquals(
            [ManagedVcpOperation.Inspect, ManagedVcpOperation.Snapshot]));
    }

    [Fact]
    public void KeepsPowerOutOfInspectProfilesAndSnapshotsUntilTheDedicatedPlannerIsEnabled()
    {
        var power = VcpSettingCatalog.Require("power");

        Assert.Equal(0xD6, power.Code);
        Assert.Equal(VcpValueKind.Special, power.Kind);
        Assert.Equal(VcpSafetyClass.Power, power.SafetyClass);
        Assert.Equal(SnapshotImportPolicy.Never, power.ImportPolicy);
        Assert.False(power.WriteEnabled);
        Assert.Null(power.Settle);
        Assert.True(power.AllowedOperations.SetEquals([ManagedVcpOperation.Power]));
    }

    [Fact]
    public void RequireRejectsUnknownNamesWithFriendlyNamesOnly()
    {
        var exception = Assert.Throws<ConfigException>(() => VcpSettingCatalog.Require("D6"));

        Assert.Contains("brightness", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("D6", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0x", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("60", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
