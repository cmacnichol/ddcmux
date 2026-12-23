using System.Text.Json;

namespace DdcMux.Core.Tests;

public class SettingsConfigValidatorTests
{
    [Fact]
    public void NewConfigsDefaultToSchemaVersionFour()
    {
        Assert.Equal(4, new DdcMuxConfig().SchemaVersion);
    }

    [Fact]
    public void AcceptsAValidProfileInASeparateNameNamespaceAndRegistersItsJsonTypes()
    {
        var config = ValidConfig();
        config.Sources.Add("Desk");

        SettingsConfigValidator.Validate(config);

        var profile = Assert.Single(config.SettingsProfiles);
        var monitor = Assert.Single(profile.Monitors);
        var setting = Assert.Single(monitor.Settings);
        Assert.Contains("Desk", JsonSerializer.Serialize(
            profile, DdcMuxJsonContext.Default.SettingsProfileConfig));
        Assert.Contains("serial-a", JsonSerializer.Serialize(
            monitor, DdcMuxJsonContext.Default.MonitorSettingsConfig));
        Assert.Contains("brightness", JsonSerializer.Serialize(
            setting, DdcMuxJsonContext.Default.SettingValueConfig));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyProfileNames(string name)
    {
        AssertInvalid(
            "Settings profile at index 0 must have a non-empty name.",
            config => config.SettingsProfiles[0].Name = name);
    }

    [Fact]
    public void RejectsProfileNamesThatDifferOnlyByCase()
    {
        AssertInvalid(
            "Settings profile name 'desk' is duplicated; names must be unique case-insensitively.",
            config => config.SettingsProfiles.Add(new SettingsProfileConfig
            {
                Name = "desk",
                Monitors =
                {
                    new MonitorSettingsConfig
                    {
                        EdidSerial = "serial-a",
                        Settings =
                        {
                            new SettingValueConfig { Name = "brightness", Value = 30 }
                        }
                    }
                }
            }));
    }

    [Fact]
    public void RejectsProfilesWithoutMonitorBlocks()
    {
        AssertInvalid(
            "Settings profile 'Desk' must contain at least one monitor.",
            config => config.SettingsProfiles[0].Monitors.Clear());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyMonitorSerials(string serial)
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor at index 0 must have a non-empty EDID serial.",
            config => config.SettingsProfiles[0].Monitors[0].EdidSerial = serial);
    }

    [Fact]
    public void RejectsMonitorSerialsThatDifferOnlyByCaseWithinAProfile()
    {
        AssertInvalid(
            "Settings profile 'Desk' contains duplicate monitor serial 'SERIAL-A'.",
            config => config.SettingsProfiles[0].Monitors.Add(new MonitorSettingsConfig
            {
                EdidSerial = "SERIAL-A",
                Settings =
                {
                    new SettingValueConfig { Name = "brightness", Value = 30 }
                }
            }));
    }

    [Fact]
    public void RejectsMonitorSerialsThatAreNotConfigured()
    {
        AssertInvalid(
            "Settings profile 'Desk' refers to unknown configured monitor serial 'missing'.",
            config => config.SettingsProfiles[0].Monitors[0].EdidSerial = "missing");
    }

    [Fact]
    public void MatchesConfiguredMonitorSerialsCaseInsensitively()
    {
        var config = ValidConfig();
        config.SettingsProfiles[0].Monitors[0].EdidSerial = "SERIAL-A";

        SettingsConfigValidator.Validate(config);
    }

    [Fact]
    public void RejectsMonitorBlocksWithoutSettings()
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' must contain at least one setting.",
            config => config.SettingsProfiles[0].Monitors[0].Settings.Clear());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptySettingNames(string name)
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' setting at index 0 must have a non-empty name.",
            config => config.SettingsProfiles[0].Monitors[0].Settings[0].Name = name);
    }

    [Fact]
    public void RejectsDuplicateSettingsCaseInsensitively()
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' contains duplicate setting 'BRIGHTNESS'.",
            config => config.SettingsProfiles[0].Monitors[0].Settings.Add(
                new SettingValueConfig { Name = "BRIGHTNESS", Value = 30 }));
    }

    [Fact]
    public void RejectsUnknownSettingNames()
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' contains unknown setting 'overdrive'.",
            config => config.SettingsProfiles[0].Monitors[0].Settings[0].Name = "overdrive");
    }

    [Fact]
    public void RejectsNonCanonicalSettingNameCasing()
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' setting 'BRIGHTNESS' must use canonical name 'brightness'.",
            config => config.SettingsProfiles[0].Monitors[0].Settings[0].Name = "BRIGHTNESS");
    }

    [Fact]
    public void RejectsSettingsWithoutWriteEnabledProfilePermission()
    {
        AssertInvalid(
            "Settings profile 'Desk' monitor 'serial-a' setting 'contrast' is not write-enabled for profiles.",
            config => config.SettingsProfiles[0].Monitors[0].Settings[0].Name = "contrast");
    }

    [Theory]
    [InlineData("input-select")]
    [InlineData("power")]
    public void AlwaysRejectsSafetyManagedSettings(string name)
    {
        AssertInvalid(
            $"Setting '{name}' is forbidden in settings profiles.",
            config => config.SettingsProfiles[0].Monitors[0].Settings[0].Name = name);
    }

    [Fact]
    public void RejectsAnExplicitlyNullSettingsProfileCollection()
    {
        var config = ValidConfig();
        config.SettingsProfiles = null!;

        var exception = Assert.Throws<ConfigException>(
            () => SettingsConfigValidator.Validate(config));

        Assert.Equal("Settings profiles collection must not be null.", exception.Message);
    }

    [Fact]
    public void RejectsANullProfileEntryInsteadOfDereferencingIt()
    {
        var config = ValidConfig();
        config.SettingsProfiles[0] = null!;

        Assert.Equal(
            "Settings profile at index 0 must not be null.",
            Assert.Throws<ConfigException>(
                () => SettingsConfigValidator.Validate(config)).Message);
    }

    [Fact]
    public void RejectsANullMonitorEntryInsteadOfDereferencingIt()
    {
        var config = ValidConfig();
        config.SettingsProfiles[0].Monitors[0] = null!;

        Assert.Equal(
            "Settings profile 'Desk' monitor at index 0 must not be null.",
            Assert.Throws<ConfigException>(
                () => SettingsConfigValidator.Validate(config)).Message);
    }

    [Fact]
    public void RejectsANullSettingEntryInsteadOfDereferencingIt()
    {
        var config = ValidConfig();
        config.SettingsProfiles[0].Monitors[0].Settings[0] = null!;

        Assert.Equal(
            "Settings profile 'Desk' monitor 'serial-a' setting at index 0 must not be null.",
            Assert.Throws<ConfigException>(
                () => SettingsConfigValidator.Validate(config)).Message);
    }

    private static void AssertInvalid(string expectedMessage, Action<DdcMuxConfig> mutate)
    {
        var config = ValidConfig();
        mutate(config);

        var exception = Assert.Throws<ConfigException>(
            () => SettingsConfigValidator.Validate(config));

        Assert.Equal(expectedMessage, exception.Message);
    }

    private static DdcMuxConfig ValidConfig() => new()
    {
        Monitors =
        {
            new MonitorConfig { Alias = "Left", EdidSerial = "serial-a" }
        },
        SettingsProfiles =
        {
            new SettingsProfileConfig
            {
                Name = "Desk",
                Monitors =
                {
                    new MonitorSettingsConfig
                    {
                        EdidSerial = "serial-a",
                        Settings =
                        {
                            new SettingValueConfig { Name = "brightness", Value = 42 }
                        }
                    }
                }
            }
        }
    };
}
