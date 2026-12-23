using System.Collections.Concurrent;
using System.Text.Json;

namespace DdcMux.Core.Tests;

public class ConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ddcmuxtest-" + Guid.NewGuid().ToString("N"));

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static byte[] VersionThreeBytes() => System.Text.Encoding.UTF8.GetBytes("""
        {
          "schemaVersion": 3,
          "sources": ["This PC", "Work laptop"],
          "desiredSource": "This PC",
          "monitors": [
            {
              "alias": "TopLeft",
              "edidSerial": "1002",
              "model": "Q27G2G4",
              "uid": 268,
              "inputs": [
                { "value": 17, "label": "This PC" },
                { "value": 18, "label": "Work laptop" },
                { "value": 15 }
              ]
            }
          ]
        }
        """);

    private byte[] WriteVersionThreeConfig(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = VersionThreeBytes();
        File.WriteAllBytes(path, bytes);
        return bytes;
    }

    private static void AssertInputProjectionUnchanged(
        byte[] originalBytes,
        byte[] savedBytes,
        string expectedDesiredSource)
    {
        using var original = JsonDocument.Parse(originalBytes);
        using var saved = JsonDocument.Parse(savedBytes);

        Assert.True(JsonElement.DeepEquals(
            original.RootElement.GetProperty("sources"),
            saved.RootElement.GetProperty("sources")));
        Assert.Equal(expectedDesiredSource, saved.RootElement.GetProperty("desiredSource").GetString());
        Assert.True(JsonElement.DeepEquals(
            original.RootElement.GetProperty("monitors"),
            saved.RootElement.GetProperty("monitors")));

        var originalMonitors = original.RootElement.GetProperty("monitors");
        var savedMonitors = saved.RootElement.GetProperty("monitors");
        Assert.Equal(originalMonitors.GetArrayLength(), savedMonitors.GetArrayLength());
        for (var monitorIndex = 0; monitorIndex < originalMonitors.GetArrayLength(); monitorIndex++)
        {
            var originalInputs = originalMonitors[monitorIndex].GetProperty("inputs");
            var savedInputs = savedMonitors[monitorIndex].GetProperty("inputs");
            Assert.Equal(originalInputs.GetArrayLength(), savedInputs.GetArrayLength());
            for (var inputIndex = 0; inputIndex < originalInputs.GetArrayLength(); inputIndex++)
                Assert.True(JsonElement.DeepEquals(originalInputs[inputIndex], savedInputs[inputIndex]));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static DdcMuxConfig SampleConfig() => new()
    {
        SchemaVersion = 3,
        Sources = { "This PC", "Work laptop" },
        DesiredSource = "This PC",
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs =
                {
                    new InputMapping { Value = 17, Label = "This PC" },
                    new InputMapping { Value = 18, Label = "Work laptop" },
                    new InputMapping { Value = 15, Label = null }
                }
            }
        }
    };

    [Fact]
    public void RoundTripsThroughDisk()
    {
        var path = PathFor("config.json");
        ConfigStore.Save(SampleConfig(), path);

        var loaded = ConfigStore.Load(path);

        Assert.Equal(3, loaded.SchemaVersion);
        Assert.Equal("This PC", loaded.DesiredSource);
        Assert.Equal(new[] { "This PC", "Work laptop" }, loaded.Sources);

        var m = Assert.Single(loaded.Monitors);
        Assert.Equal("TopLeft", m.Alias);
        Assert.Equal("1002", m.EdidSerial);
        Assert.Equal("Q27G2G4", m.Model);
        Assert.Equal(268u, m.Uid);
        Assert.Equal(3, m.Inputs.Count);
    }

    [Fact]
    public void PreservesNullLabelAsDistinctFromMissing()
    {
        var path = PathFor("config.json");
        ConfigStore.Save(SampleConfig(), path);

        var dead = ConfigStore.Load(path).Monitors[0].Inputs.Single(i => i.Value == 15);
        Assert.Null(dead.Label);
    }

    [Fact]
    public void CreatesDirectoryOnSave()
    {
        var path = Path.Combine(_dir, "nested", "deeper", "config.json");
        ConfigStore.Save(SampleConfig(), path);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void ConditionalSaveRefusesANativeConfigThatAppearedAfterTheSnapshot()
    {
        var path = PathFor("config.json");
        var snapshot = ConfigStore.LoadForUpdate(path);
        var concurrent = SampleConfig();
        concurrent.DesiredSource = "Work laptop";
        ConfigStore.Save(concurrent, path);
        var concurrentBytes = File.ReadAllBytes(path);

        var exception = Assert.Throws<ConfigException>(() =>
            ConfigStore.SaveIfUnchanged(SampleConfig(), path, snapshot.Version));

        Assert.Contains("changed while this command was running", exception.Message);
        Assert.Equal(concurrentBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void ConditionalSaveRefusesANativeConfigThatChangedAfterTheSnapshot()
    {
        var path = PathFor("config.json");
        ConfigStore.Save(SampleConfig(), path);
        var snapshot = ConfigStore.LoadForUpdate(path);
        var concurrent = SampleConfig();
        concurrent.Sources.Add("Console");
        ConfigStore.Save(concurrent, path);
        var concurrentBytes = File.ReadAllBytes(path);

        var replacement = SampleConfig();
        replacement.Sources.Add("Travel");
        var exception = Assert.Throws<ConfigException>(() =>
            ConfigStore.SaveIfUnchanged(replacement, path, snapshot.Version));

        Assert.Contains("changed while this command was running", exception.Message);
        Assert.Equal(concurrentBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void ConditionalSaveReturnsPublishedPayloadVersionWhenDestinationChangesImmediatelyAfterPublish()
    {
        var path = PathFor("config.json");
        var snapshot = ConfigStore.LoadForUpdate(path);

        var externalPath = PathFor("external-editor.json");
        var external = SampleConfig();
        external.Sources.Add("External editor");
        external.DesiredSource = "External editor";
        ConfigStore.Save(external, externalPath);
        var externalBytes = File.ReadAllBytes(externalPath);

        var published = SampleConfig();
        published.Sources.Add("Published by setup");
        var returnedVersion = ConfigStore.SaveIfUnchanged(
            published,
            path,
            snapshot.Version,
            savedPath => File.WriteAllBytes(savedPath, externalBytes));

        var externalVersion = ConfigStore.LoadForUpdate(path).Version;
        Assert.NotEqual(externalVersion, returnedVersion);

        var later = SampleConfig();
        later.Sources.Add("Later save");
        var exception = Assert.Throws<ConfigException>(() =>
            ConfigStore.SaveIfUnchanged(later, path, returnedVersion));

        Assert.Contains("changed while this command was running", exception.Message);
        Assert.Equal(externalBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ConcurrentReadersObserveOnlyCompleteSnapshotsDuringSave()
    {
        const int replacementSourceCount = 150_000;
        var path = PathFor("config.json");
        ConfigStore.Save(SampleConfig(), path);

        var suffix = new string('x', 96);
        var replacement = new DdcMuxConfig
        {
            Sources = Enumerable.Range(0, replacementSourceCount)
                .Select(i => $"Source-{i:D6}-{suffix}")
                .ToList()
        };

        var failures = new ConcurrentQueue<Exception>();
        using var readerReady = new ManualResetEventSlim();
        using var stopReading = new CancellationTokenSource();
        var observations = 0;

        var reader = Task.Run(() =>
        {
            readerReady.Set();

            while (!stopReading.IsCancellationRequested)
            {
                try
                {
                    var snapshot = ConfigStore.Load(path);

                    if (snapshot.Sources.Count is not 2 &&
                        snapshot.Sources.Count is not replacementSourceCount)
                    {
                        throw new InvalidDataException(
                            $"Observed an incomplete config with {snapshot.Sources.Count} sources.");
                    }

                    observations++;
                }
                catch (Exception ex)
                {
                    failures.Enqueue(ex);
                    stopReading.Cancel();
                }
            }
        });

        readerReady.Wait();
        try
        {
            for (var i = 0; i < 3; i++)
                ConfigStore.Save(replacement, path);
        }
        finally
        {
            stopReading.Cancel();
        }

        await reader;

        Assert.True(observations > 0);
        Assert.Empty(failures);
        Assert.Equal(replacementSourceCount, ConfigStore.Load(path).Sources.Count);
    }

    [Fact]
    public void ReturnsEmptyConfigWhenFileMissing()
    {
        var loaded = ConfigStore.Load(PathFor("does-not-exist.json"));
        Assert.Equal(4, loaded.SchemaVersion);
        Assert.Empty(loaded.Monitors);
        Assert.Empty(loaded.Sources);
        Assert.Null(loaded.DesiredSource);
    }

    [Fact]
    public void ThrowsHelpfullyWhenPathIsAnExistingDirectory()
    {
        var path = PathFor("config-directory");
        Directory.CreateDirectory(path);

        var ex = Assert.Throws<ConfigException>(() => ConfigStore.Load(path));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public void ThrowsHelpfullyOnMalformedJson()
    {
        var path = PathFor("bad.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "{ this is not json");

        var ex = Assert.Throws<ConfigException>(() => ConfigStore.Load(path));
        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public void WritesIndentedJsonSoUsersCanEditIt()
    {
        var path = PathFor("config.json");
        ConfigStore.Save(SampleConfig(), path);
        Assert.Contains("\n", File.ReadAllText(path));
    }

    [Fact]
    public void SavingASchemaVersionThreeConfigDoesNotCreateAVersionFourHybridDocument()
    {
        var path = PathFor("config.json");
        var config = SampleConfig();

        ConfigStore.Save(config, path);

        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(3, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.False(document.RootElement.TryGetProperty("settingsProfiles", out _));
    }

    [Fact]
    public void RoundTripsSettingsProfilesWhenSavingASchemaVersionFourConfig()
    {
        var path = PathFor("config.json");
        var config = SampleConfig();
        config.SchemaVersion = 4;
        config.SettingsProfiles.Add(new SettingsProfileConfig
        {
            Name = "Night",
            Monitors =
            {
                new MonitorSettingsConfig
                {
                    EdidSerial = "1002",
                    Settings =
                    {
                        new SettingValueConfig { Name = "brightness", Value = 12 }
                    }
                }
            }
        });

        ConfigStore.Save(config, path);
        var reloaded = ConfigStore.Load(path);

        Assert.Equal(4, reloaded.SchemaVersion);
        var profile = Assert.Single(reloaded.SettingsProfiles);
        Assert.Equal("Night", profile.Name);
        var monitor = Assert.Single(profile.Monitors);
        Assert.Equal("1002", monitor.EdidSerial);
        var setting = Assert.Single(monitor.Settings);
        Assert.Equal("brightness", setting.Name);
        Assert.Equal(12u, setting.Value);
    }

    [Fact]
    public void FullViewUpgradesVersionThreeInMemoryWithoutWriting()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);

        var snapshot = ConfigStore.LoadFullForUpdate(path);

        Assert.Equal(4, snapshot.Config.SchemaVersion);
        Assert.Empty(snapshot.Config.SettingsProfiles);
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.False(File.Exists(PathFor("config.v3.bak")));
    }

    [Fact]
    public void InputViewUpgradesVersionThreeInMemoryWithoutWriting()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);

        var snapshot = ConfigStore.LoadInputForUpdate(path);

        Assert.Equal(4, snapshot.Document.SchemaVersion);
        Assert.True(snapshot.Document.SettingsProfiles.HasValue);
        Assert.Equal(0, snapshot.Document.SettingsProfiles.Value.GetArrayLength());
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.False(File.Exists(PathFor("config.v3.bak")));
    }

    [Fact]
    public void FirstFullSaveBacksUpExactVersionThreeBytesBeforePublishingVersionFour()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version);

        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
        var savedBytes = File.ReadAllBytes(path);
        using var saved = JsonDocument.Parse(savedBytes);
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, saved.RootElement.GetProperty("settingsProfiles").GetArrayLength());
        AssertInputProjectionUnchanged(originalBytes, savedBytes, "This PC");
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void FirstInputOnlySaveBacksUpExactVersionThreeBytesBeforePublishingVersionFour()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);
        var snapshot = ConfigStore.LoadInputForUpdate(path);
        var updated = snapshot.Document with { DesiredSource = "Work laptop" };

        ConfigStore.SaveInputIfUnchanged(updated, path, snapshot.Version);

        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
        var savedBytes = File.ReadAllBytes(path);
        using var saved = JsonDocument.Parse(savedBytes);
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, saved.RootElement.GetProperty("settingsProfiles").GetArrayLength());
        AssertInputProjectionUnchanged(originalBytes, savedBytes, "Work laptop");
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void ExistingVersionThreeBackupWinsWithoutBeingOverwritten()
    {
        var path = PathFor("config.json");
        WriteVersionThreeConfig(path);
        var existingBackup = System.Text.Encoding.UTF8.GetBytes("existing backup wins exactly");
        var backupPath = ConfigMigration.Version3BackupPath(path);
        File.WriteAllBytes(backupPath, existingBackup);
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version);

        Assert.Equal(existingBackup, File.ReadAllBytes(backupPath));
        using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void AcceptedPascalCaseSchemaVersionStillGetsAnExactVersionThreeBackup()
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        var originalBytes = System.Text.Encoding.UTF8.GetBytes(
            System.Text.Encoding.UTF8.GetString(VersionThreeBytes())
                .Replace("\"schemaVersion\"", "\"SchemaVersion\"", StringComparison.Ordinal));
        File.WriteAllBytes(path, originalBytes);
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version);

        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
    }

    [Fact]
    public void FullViewCanSaveAnAcceptedNullJsonRoot()
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "null");
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version);

        using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public void InputViewCanSaveAnAcceptedNullJsonRoot()
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "null");
        var snapshot = ConfigStore.LoadInputForUpdate(path);

        ConfigStore.SaveInputIfUnchanged(snapshot.Document, path, snapshot.Version);

        using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Theory]
    [InlineData("schemaVersion")]
    [InlineData("SchemaVersion")]
    public void FirstFullSaveUsesTheLastDuplicateSchemaVersionForBackupDetection(string finalSchemaProperty)
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        var originalBytes = System.Text.Encoding.UTF8.GetBytes($$"""
            {
              "schemaVersion": 4,
              "sources": [],
              "monitors": [],
              "{{finalSchemaProperty}}": 3
            }
            """);
        File.WriteAllBytes(path, originalBytes);
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version);

        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
    }

    [Theory]
    [InlineData("schemaVersion")]
    [InlineData("SchemaVersion")]
    public void FirstInputSaveUsesTheLastDuplicateSchemaVersionForBackupDetection(string finalSchemaProperty)
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        var originalBytes = System.Text.Encoding.UTF8.GetBytes($$"""
            {
              "schemaVersion": 4,
              "sources": [],
              "monitors": [],
              "{{finalSchemaProperty}}": 3
            }
            """);
        File.WriteAllBytes(path, originalBytes);
        var snapshot = ConfigStore.LoadInputForUpdate(path);

        ConfigStore.SaveInputIfUnchanged(snapshot.Document, path, snapshot.Version);

        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
    }

    [Fact]
    public void BackupPublicationFailureLeavesVersionThreeConfigUntouched()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);
        Directory.CreateDirectory(ConfigMigration.Version3BackupPath(path));
        var snapshot = ConfigStore.LoadFullForUpdate(path);

        Assert.Throws<ConfigException>(() =>
            ConfigStore.SaveIfUnchanged(snapshot.Config, path, snapshot.Version));

        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentFirstMigrationSavesCreateOneExactBackupAndOneVersionFourConfig()
    {
        var path = PathFor("config.json");
        var originalBytes = WriteVersionThreeConfig(path);
        var full = ConfigStore.LoadFullForUpdate(path);
        var input = ConfigStore.LoadInputForUpdate(path);
        var updatedInput = input.Document with { DesiredSource = "Work laptop" };
        using var start = new ManualResetEventSlim();
        var failures = new ConcurrentQueue<Exception>();
        var successes = 0;

        Task RunSave(Action save) => Task.Run(() =>
        {
            start.Wait();
            try
            {
                save();
                Interlocked.Increment(ref successes);
            }
            catch (Exception ex)
            {
                failures.Enqueue(ex);
            }
        });

        var fullSave = RunSave(() => ConfigStore.SaveIfUnchanged(full.Config, path, full.Version));
        var inputSave = RunSave(() =>
            ConfigStore.SaveInputIfUnchanged(updatedInput, path, input.Version));
        start.Set();

        await Task.WhenAll(fullSave, inputSave);

        Assert.Equal(1, successes);
        Assert.IsType<ConfigException>(Assert.Single(failures));
        Assert.Equal(originalBytes, File.ReadAllBytes(ConfigMigration.Version3BackupPath(path)));
        using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(4, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0, saved.RootElement.GetProperty("settingsProfiles").GetArrayLength());
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void InputViewKeepsLargeSettingsProfilesOpaqueWhenDesiredSourceChanges()
    {
        var path = PathFor("config.json");
        var profiles = Enumerable.Range(0, 1_000)
            .Select(i => new { name = $"Profile {i}", monitors = Array.Empty<object>() })
            .ToArray();
        var original = new
        {
            schemaVersion = 4,
            sources = new[] { "This PC", "Work laptop" },
            desiredSource = "This PC",
            monitors = new[]
            {
                new { alias = "TopLeft", edidSerial = "1002", model = "Q27G2G4", uid = 268, inputs = Array.Empty<object>() }
            },
            settingsProfiles = profiles
        };
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, JsonSerializer.Serialize(original));

        var snapshot = ConfigStore.LoadInputForUpdate(path);

        Assert.True(snapshot.Document.SettingsProfiles.HasValue);
        Assert.Equal(JsonValueKind.Array, snapshot.Document.SettingsProfiles.Value.ValueKind);
        Assert.Equal(1_000, snapshot.Document.SettingsProfiles.Value.GetArrayLength());
        var updated = snapshot.Document with { DesiredSource = "Work laptop" };
        ConfigStore.SaveInputIfUnchanged(updated, path, snapshot.Version);

        using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal("Work laptop", saved.RootElement.GetProperty("desiredSource").GetString());
        Assert.True(JsonElement.DeepEquals(
            JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(profiles)).RootElement,
            saved.RootElement.GetProperty("settingsProfiles")));
    }

    [Fact]
    public void InputViewAllowsSemanticallyInvalidSettingsProfilesButFullViewRejectsThem()
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, """
            {
              "schemaVersion": 4,
              "sources": ["This PC"],
              "desiredSource": "This PC",
              "monitors": [
                { "alias": "TopLeft", "edidSerial": "1002", "model": "Q27G2G4", "uid": 268, "inputs": [] }
              ],
              "settingsProfiles": [
                { "name": "", "monitors": [] }
              ]
            }
            """);

        var input = ConfigStore.LoadInputForUpdate(path);
        ConfigStore.SaveInputIfUnchanged(input.Document, path, input.Version);

        Assert.Throws<ConfigException>(() => ConfigStore.LoadFullForUpdate(path));
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 99, \"sources\": [], \"monitors\": [] }")]
    [InlineData("{ \"schemaVersion\": 4, \"sources\": [\"This PC\", \"this pc\"], \"monitors\": [] }")]
    [InlineData("{ \"schemaVersion\": 4, \"sources\": [], \"monitors\": [{ \"alias\": \"\", \"edidSerial\": \"1002\", \"inputs\": [] }] }")]
    public void BothViewsRejectInvalidSharedInput(string json)
    {
        var path = PathFor("config.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, json);

        Assert.Throws<ConfigException>(() => ConfigStore.LoadInputForUpdate(path));
        Assert.Throws<ConfigException>(() => ConfigStore.LoadFullForUpdate(path));
    }

    [Fact]
    public void FindsMonitorByAliasCaseInsensitively()
    {
        var cfg = SampleConfig();
        Assert.NotNull(cfg.FindByAlias("topleft"));
        Assert.NotNull(cfg.FindByAlias("TopLeft"));
        Assert.Null(cfg.FindByAlias("Nope"));
    }

    [Fact]
    public void FindsMonitorBySerial()
    {
        var cfg = SampleConfig();
        Assert.Equal("TopLeft", cfg.FindBySerial("1002")!.Alias);
        Assert.Null(cfg.FindBySerial("0000"));
    }

    [Fact]
    public void MapsBetweenLabelsAndInputValues()
    {
        var m = SampleConfig().Monitors[0];
        Assert.Equal(18u, m.InputForLabel("Work laptop"));
        Assert.Equal(18u, m.InputForLabel("work laptop"));
        Assert.Null(m.InputForLabel("Console"));
        Assert.Equal("This PC", m.LabelForInput(17));
        Assert.Null(m.LabelForInput(15));
        Assert.Null(m.LabelForInput(99));
    }

    [Fact]
    public void DefaultAndLegacyPathsPointWhereTheSpecSays()
    {
        Assert.EndsWith(Path.Combine("DdcMux", "config.json"), ConfigStore.DefaultPath);
        Assert.EndsWith(Path.Combine("ControlMyMonitorWrapper", "config.json"), ConfigStore.LegacyPath);
        Assert.NotEqual(ConfigStore.DefaultPath, ConfigStore.LegacyPath);
    }
}
