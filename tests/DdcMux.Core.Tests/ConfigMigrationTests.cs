namespace DdcMux.Core.Tests;

public class ConfigMigrationTests
{
    private static string LoadFixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static MigrationResult MigrateRealConfig()
        => ConfigMigration.FromLegacyJson(LoadFixture("config-v2.json"));

    [Fact]
    public void VersionThreeBackupPathIsASiblingOfTheConfig()
    {
        var configPath = Path.Combine("root", "nested", "config.json");

        var backupPath = ConfigMigration.Version3BackupPath(configPath);

        Assert.Equal(Path.Combine("root", "nested", "config.v3.bak"), backupPath);
    }

    [Fact]
    public void MigratesTheRealConfigWithoutErrors()
    {
        var result = MigrateRealConfig();
        Assert.Empty(result.Errors);
        Assert.Equal(3, result.Config.SchemaVersion);
    }

    [Fact]
    public void CarriesMonitorIdentityAcrossUnchanged()
    {
        var cfg = MigrateRealConfig().Config;

        Assert.Equal(3, cfg.Monitors.Count);

        var topLeft = cfg.FindByAlias("TopLeft")!;
        Assert.Equal("1002", topLeft.EdidSerial);
        Assert.Equal("Q27G2G4", topLeft.Model);
        Assert.Equal(268u, topLeft.Uid);

        Assert.Equal("1001", cfg.FindByAlias("TopRight")!.EdidSerial);
        Assert.Equal("DEMO000001", cfg.FindByAlias("Main")!.EdidSerial);
        Assert.Equal("Odyssey G95NC", cfg.FindByAlias("Main")!.Model);
    }

    [Fact]
    public void InvertsProfilesIntoPerMonitorInputLabels()
    {
        var cfg = MigrateRealConfig().Config;

        var topLeft = cfg.FindByAlias("TopLeft")!;
        Assert.Equal("Home", topLeft.LabelForInput(17));
        Assert.Equal("Work", topLeft.LabelForInput(18));

        var topRight = cfg.FindByAlias("TopRight")!;
        Assert.Equal("Home", topRight.LabelForInput(15));
        Assert.Equal("Work", topRight.LabelForInput(18));

        var main = cfg.FindByAlias("Main")!;
        Assert.Equal("Home", main.LabelForInput(15));
        Assert.Equal("Work", main.LabelForInput(17));
    }

    [Fact]
    public void CollectsProfileNamesAsSources()
    {
        var cfg = MigrateRealConfig().Config;
        Assert.Equal(2, cfg.Sources.Count);
        Assert.Contains("Home", cfg.Sources);
        Assert.Contains("Work", cfg.Sources);
    }

    [Fact]
    public void EverySourceLabelUsedIsDeclaredInSources()
    {
        var cfg = MigrateRealConfig().Config;
        foreach (var m in cfg.Monitors)
            foreach (var i in m.Inputs)
                if (i.Label is not null)
                    Assert.Contains(i.Label, cfg.Sources);
    }

    [Fact]
    public void IgnoresNonInputSelectCodes()
    {
        const string json = """
        {
          "SchemaVersion": 2,
          "Profiles": { "Dim": [ { "Value": 30, "VCPCode": "10", "Monitor": "TopLeft" } ] },
          "Monitors": { "TopLeft": { "EdidSerial": "1002", "Model": "Q27G2G4", "Uid": 268 } }
        }
        """;

        var result = ConfigMigration.FromLegacyJson(json);

        Assert.Empty(result.Config.FindByAlias("TopLeft")!.Inputs);
        Assert.DoesNotContain("Dim", result.Config.Sources);
        Assert.Contains(result.Warnings, w => w.Contains("Dim") && w.Contains("10"));
    }

    [Fact]
    public void FlagsProfileAssigningTwoInputsToOneMonitor()
    {
        const string json = """
        {
          "SchemaVersion": 2,
          "Profiles": { "Work": [
            { "Value": 17, "VCPCode": "60", "Monitor": "TopLeft" },
            { "Value": 18, "VCPCode": "60", "Monitor": "TopLeft" } ] },
          "Monitors": { "TopLeft": { "EdidSerial": "1002", "Model": "Q27G2G4", "Uid": 268 } }
        }
        """;

        var result = ConfigMigration.FromLegacyJson(json);
        Assert.Contains(result.Errors, e => e.Contains("Work") && e.Contains("TopLeft"));
    }

    [Fact]
    public void FlagsTwoProfilesClaimingTheSameInputValue()
    {
        const string json = """
        {
          "SchemaVersion": 2,
          "Profiles": {
            "Work": [ { "Value": 17, "VCPCode": "60", "Monitor": "TopLeft" } ],
            "Home": [ { "Value": 17, "VCPCode": "60", "Monitor": "TopLeft" } ]
          },
          "Monitors": { "TopLeft": { "EdidSerial": "1002", "Model": "Q27G2G4", "Uid": 268 } }
        }
        """;

        var result = ConfigMigration.FromLegacyJson(json);
        Assert.Contains(result.Errors, e => e.Contains("17") && e.Contains("TopLeft"));
    }

    [Fact]
    public void ReportsV1StringMonitorsAsNeedingRedetection()
    {
        const string json = """
        {
          "Monitors": { "TopLeft": "\\\\.\\DISPLAY1\\Monitor0" },
          "Profiles": {}
        }
        """;

        var result = ConfigMigration.FromLegacyJson(json);

        Assert.Empty(result.Config.Monitors);
        Assert.Contains(result.Warnings, w => w.Contains("TopLeft") && w.Contains("ddcmux setup"));
    }

    [Fact]
    public void SkipsProfileEntriesNamingUnknownMonitors()
    {
        const string json = """
        {
          "SchemaVersion": 2,
          "Profiles": { "Work": [ { "Value": 17, "VCPCode": "60", "Monitor": "Ghost" } ] },
          "Monitors": { "TopLeft": { "EdidSerial": "1002", "Model": "Q27G2G4", "Uid": 268 } }
        }
        """;

        var result = ConfigMigration.FromLegacyJson(json);
        Assert.Contains(result.Warnings, w => w.Contains("Ghost"));
        Assert.Empty(result.Config.FindByAlias("TopLeft")!.Inputs);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{ \"Work\": null }")]
    [InlineData("{ \"Work\": [ null ] }")]
    [InlineData("{ \"Work\": [ { \"Value\": 17, \"VCPCode\": null, \"Monitor\": \"TopLeft\" } ] }")]
    [InlineData("{ \"Work\": [ { \"Value\": 17, \"VCPCode\": \"60\", \"Monitor\": null } ] }")]
    [InlineData("{ \"Work\": [ { \"Value\": -1, \"VCPCode\": \"60\", \"Monitor\": \"TopLeft\" } ] }")]
    public void UnusableProfileDataIsSkippedAndTheMonitorIsStillMigrated(string profiles)
    {
        var result = ConfigMigration.FromLegacyJson($$"""
        {
          "SchemaVersion": 2,
          "Profiles": {{profiles}},
          "Monitors": { "TopLeft": { "EdidSerial": "1002", "Model": null, "Uid": 268 } }
        }
        """);

        var monitor = Assert.Single(result.Config.Monitors);
        Assert.Equal("1002", monitor.EdidSerial);
        Assert.Equal("", monitor.Model);
        Assert.Empty(monitor.Inputs);
        Assert.Empty(result.Config.Sources);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("[]")]
    [InlineData("{ \"EdidSerial\": \"1002\", \"Uid\": \"not a number\" }")]
    public void AMonitorEntryOfTheWrongShapeIsReportedAndSkipped(string entry)
    {
        var result = ConfigMigration.FromLegacyJson($$"""
        { "Monitors": { "Broken": {{entry}}, "Good": { "EdidSerial": "1001" } }, "Profiles": {} }
        """);

        Assert.Equal("Good", Assert.Single(result.Config.Monitors).Alias);
        Assert.Contains(result.Warnings, w => w.Contains("Broken") && w.Contains("ddcmux setup"));
    }

    [Theory]
    [InlineData("{ \"Monitors\": [ 5 ] }")]
    [InlineData("{ \"Monitors\": {}, \"Profiles\": 5 }")]
    public void ALegacyFileOfTheWrongShapeIsAConfigError(string json)
        => Assert.Throws<ConfigException>(() => ConfigMigration.FromLegacyJson(json));

    [Fact]
    public void ThrowsConfigExceptionOnMalformedLegacyJson()
        => Assert.Throws<ConfigException>(() => ConfigMigration.FromLegacyJson("{ nope"));

    [Fact]
    public void MigrationIsIdempotentOnItsOwnOutput()
    {
        var first = MigrateRealConfig().Config;
        var json = System.Text.Json.JsonSerializer.Serialize(first, DdcMuxJsonContext.Default.DdcMuxConfig);
        var second = ConfigMigration.FromLegacyJson(json).Config;

        Assert.Equal(3, second.Monitors.Count);
        foreach (var m in second.Monitors)
            Assert.Equal(m.Inputs.Count, m.Inputs.Select(i => i.Value).Distinct().Count());
    }

    [Fact]
    public void MigratesTheLiveLegacyFileIfPresent()
    {
        if (!File.Exists(ConfigStore.LegacyPath)) return;

        var result = ConfigMigration.FromLegacyJson(File.ReadAllText(ConfigStore.LegacyPath));

        Assert.Empty(result.Errors);
        Assert.NotEmpty(result.Config.Monitors);
        foreach (var m in result.Config.Monitors)
            Assert.False(string.IsNullOrWhiteSpace(m.EdidSerial));
    }
}
