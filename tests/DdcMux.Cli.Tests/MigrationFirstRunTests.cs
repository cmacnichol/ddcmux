using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

public sealed class MigrationFirstRunTests : IDisposable
{
    private const string ValidLegacyJson = """
        {
          "SchemaVersion": 2,
          "Profiles": {
            "Work": [
              { "Value": 18, "VCPCode": "60", "Monitor": "TopLeft" }
            ]
          },
          "Monitors": {
            "TopLeft": {
              "EdidSerial": "1002",
              "Model": "Q27G2G4",
              "Uid": 268
            }
          }
        }
        """;

    private const string ConflictingLegacyJson = """
        {
          "SchemaVersion": 2,
          "Profiles": {
            "Work": [
              { "Value": 17, "VCPCode": "60", "Monitor": "TopLeft" }
            ],
            "Home": [
              { "Value": 17, "VCPCode": "60", "Monitor": "TopLeft" }
            ]
          },
          "Monitors": {
            "TopLeft": {
              "EdidSerial": "1002",
              "Model": "Q27G2G4",
              "Uid": 268
            }
          }
        }
        """;

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "ddcmux-cli-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void MigrationConflictThrowsConfigExceptionWithoutWritingTarget()
    {
        var legacyPath = PathFor("legacy.json");
        var targetPath = PathFor("config.json");
        WriteLegacy(legacyPath, ConflictingLegacyJson);

        var exception = Assert.Throws<ConfigException>(() =>
            CommandContext.Create(
                configPath: targetPath,
                legacyPath: legacyPath,
                hardware: new FakeHardware()));

        Assert.Contains("claimed by both", exception.Message);
        Assert.False(File.Exists(targetPath));
        Assert.Equal(ConflictingLegacyJson, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void SetupContextLoadsLegacyInMemoryWithoutPublishingTheNativeConfig()
    {
        var legacyPath = PathFor("legacy.json");
        var targetPath = PathFor("native/config.json");
        WriteLegacy(legacyPath, ValidLegacyJson);

        var context = CommandContext.CreateWithDeferredMigration(
            configPath: targetPath,
            legacyPath: legacyPath,
            hardware: new FakeHardware());

        Assert.Equal(["Work"], context.Config.Sources);
        Assert.Equal("1002", Assert.Single(context.Config.Monitors).EdidSerial);
        Assert.False(File.Exists(targetPath));
        Assert.Equal(ValidLegacyJson, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void NormalCommandContextRetainsEagerLegacyMigration()
    {
        var legacyPath = PathFor("legacy.json");
        var targetPath = PathFor("native/config.json");
        WriteLegacy(legacyPath, ValidLegacyJson);

        var context = CommandContext.Create(
            configPath: targetPath,
            legacyPath: legacyPath,
            hardware: new FakeHardware());

        Assert.Equal(["Work"], context.Config.Sources);
        Assert.True(File.Exists(targetPath));
        Assert.Equal(["Work"], ConfigStore.Load(targetPath).Sources);
        Assert.Equal(ValidLegacyJson, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void RuntimeConfigPathsUseIsolatedEnvironmentOverrides()
    {
        var configPath = PathFor("isolated/native/config.json");
        var legacyPath = PathFor("isolated/legacy/config.json");
        var values = new Dictionary<string, string?>
        {
            ["DDCMUX_CONFIG_PATH"] = configPath,
            ["DDCMUX_LEGACY_CONFIG_PATH"] = legacyPath
        };

        var paths = CommandPaths.Resolve(
            name => values.TryGetValue(name, out var value) ? value : null);

        Assert.Equal(Path.GetFullPath(configPath), paths.ConfigPath);
        Assert.Equal(Path.GetFullPath(legacyPath), paths.LegacyPath);
    }

    [Fact]
    public void RuntimeConfigPathsPreserveProductionDefaultsWhenNeitherOverrideIsDefined()
    {
        var paths = CommandPaths.Resolve(_ => null);

        Assert.Equal(ConfigStore.DefaultPath, paths.ConfigPath);
        Assert.Equal(ConfigStore.LegacyPath, paths.LegacyPath);
    }

    [Fact]
    public void RuntimeConfigPathsAcceptLowercaseLocalDriveAndMixedSeparators()
    {
        var driveLetter = char.ToLowerInvariant(Path.GetPathRoot(Path.GetTempPath())![0]);
        var configPath = $"{driveLetter}:/ddcmux-d6-mixed/native/config.json";
        var legacyPath = $@"{driveLetter}:\ddcmux-d6-mixed\legacy\config.json";
        var values = new Dictionary<string, string?>
        {
            ["DDCMUX_CONFIG_PATH"] = configPath,
            ["DDCMUX_LEGACY_CONFIG_PATH"] = legacyPath
        };

        var paths = CommandPaths.Resolve(
            name => values.TryGetValue(name, out var value) ? value : null);

        Assert.Equal(Path.GetFullPath(configPath), paths.ConfigPath);
        Assert.Equal(Path.GetFullPath(legacyPath), paths.LegacyPath);
    }

    [Theory]
    [MemberData(nameof(UnsafeRuntimeConfigPathPairs))]
    public void RuntimeConfigPathsRejectUnsafeOverridePairs(
        string? configOverride,
        string? legacyOverride,
        string expectedReason)
    {
        var values = new Dictionary<string, string?>
        {
            ["DDCMUX_CONFIG_PATH"] = configOverride,
            ["DDCMUX_LEGACY_CONFIG_PATH"] = legacyOverride
        };

        var exception = Assert.Throws<ConfigException>(() =>
            CommandPaths.Resolve(
                name => values.TryGetValue(name, out var value) ? value : null));

        Assert.Contains(expectedReason, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string?, string?, string> UnsafeRuntimeConfigPathPairs
    {
        get
        {
            var isolatedRoot = Path.Combine(Path.GetTempPath(), "ddcmux-d4-path-policy");
            var configPath = Path.Combine(isolatedRoot, "native", "config.json");
            var legacyPath = Path.Combine(isolatedRoot, "legacy", "config.json");
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var volumeRoot = Path.GetPathRoot(configPath)!;
            var safeConfigPath = Path.Combine(isolatedRoot, "device", "native", "config.json");
            var safeLegacyPath = Path.Combine(isolatedRoot, "device", "legacy", "config.json");
            var forwardSafeConfigPath = safeConfigPath.Replace('\\', '/');
            var forwardSafeLegacyPath = safeLegacyPath.Replace('\\', '/');

            return new TheoryData<string?, string?, string>
            {
                { configPath, null, "both be set" },
                { null, legacyPath, "both be set" },
                { configPath, "", "both be set" },
                { " ", legacyPath, "both be set" },
                { "relative-config.json", legacyPath, "local drive absolute path" },
                { configPath, "relative-legacy.json", "local drive absolute path" },
                { configPath, configPath, "different files" },
                {
                    Path.Combine(appData, "DdcMux-D4-Test", "config.json"),
                    Path.Combine(appData, "DdcMux-D4-Test", "legacy.json"),
                    "Application Data"
                },
                {
                    Path.Combine(volumeRoot, "ddcmux-d4-config", "config.json"),
                    Path.Combine(volumeRoot, "ddcmux-d4-legacy", "legacy.json"),
                    "common ancestor"
                },
                {
                    $@"\\?\{Path.Combine(appData, "DdcMux-D5-Test", "config.json")}",
                    $@"\\?\{Path.Combine(appData, "DdcMux-D5-Test", "legacy.json")}",
                    "device namespace"
                },
                {
                    $@"\\.\{Path.Combine(appData, "DdcMux-D5-Test", "config.json")}",
                    $@"\\.\{Path.Combine(appData, "DdcMux-D5-Test", "legacy.json")}",
                    "device namespace"
                },
                {
                    $@"\\?\{safeConfigPath}",
                    $@"\\?\{safeLegacyPath}",
                    "device namespace"
                },
                {
                    $"//?/{forwardSafeConfigPath}",
                    $"//?/{forwardSafeLegacyPath}",
                    "device namespace"
                },
                {
                    @"\\?\UNC\server\share\ddcmux-d5\native\config.json",
                    @"\\?\UnC\server\share\ddcmux-d5\legacy\config.json",
                    "device namespace"
                },
                {
                    @"//?/uNc/server/share/ddcmux-d5/native/config.json",
                    @"//?/UNC/server/share/ddcmux-d5/legacy/config.json",
                    "device namespace"
                },
                {
                    @"\\?\Volume{11111111-1111-1111-1111-111111111111}\ddcmux-d5\native\config.json",
                    @"\\?\Volume{11111111-1111-1111-1111-111111111111}\ddcmux-d5\legacy\config.json",
                    "device namespace"
                },
                {
                    @"\\?\gLoBaLrOoT\Device\HarddiskVolume1\ddcmux-d5\native\config.json",
                    @"\\?\GLOBALROOT\Device\HarddiskVolume1\ddcmux-d5\legacy\config.json",
                    "device namespace"
                },
                {
                    @"\\.\gLoBaLrOoT\Device\HarddiskVolume1\ddcmux-d5\native\config.json",
                    @"\\.\GLOBALROOT\Device\HarddiskVolume1\ddcmux-d5\legacy\config.json",
                    "device namespace"
                },
                {
                    @"//./c:/ddcmux-d5/native/config.json",
                    @"//./C:/ddcmux-d5/legacy/config.json",
                    "device namespace"
                },
                {
                    $@"\??\{Path.Combine(appData, "DdcMux-D6-Test", "config.json")}",
                    $@"\??\{Path.Combine(appData, "DdcMux-D6-Test", "legacy.json")}",
                    "local drive absolute path"
                },
                {
                    $"/??/{forwardSafeConfigPath}",
                    $"/??/{forwardSafeLegacyPath}",
                    "local drive absolute path"
                },
                {
                    $@"\??/{forwardSafeConfigPath}",
                    $@"\??/{forwardSafeLegacyPath}",
                    "local drive absolute path"
                },
                {
                    @"\??\uNc\server\share\ddcmux-d6\native\config.json",
                    @"\??\UNC\server\share\ddcmux-d6\legacy\config.json",
                    "local drive absolute path"
                },
                {
                    @"\??\Volume{11111111-1111-1111-1111-111111111111}\ddcmux-d6\native\config.json",
                    @"\??\volume{11111111-1111-1111-1111-111111111111}\ddcmux-d6\legacy\config.json",
                    "local drive absolute path"
                },
                {
                    @"\??\gLoBaLrOoT\Device\HarddiskVolume1\ddcmux-d6\native\config.json",
                    @"\??\GLOBALROOT\Device\HarddiskVolume1\ddcmux-d6\legacy\config.json",
                    "local drive absolute path"
                },
                {
                    @"\\server\share\ddcmux-d6\native\config.json",
                    @"\\server\share\ddcmux-d6\legacy\config.json",
                    "local drive absolute path"
                },
                {
                    @"//server/share/ddcmux-d6/native/config.json",
                    @"//server/share/ddcmux-d6/legacy/config.json",
                    "local drive absolute path"
                },
                {
                    @"\Device\HarddiskVolume1\ddcmux-d6\native\config.json",
                    @"\device\HarddiskVolume1\ddcmux-d6\legacy\config.json",
                    "local drive absolute path"
                }
            };
        }
    }

    [Fact]
    public void MigrationWriteFailureIsWrappedAsConfigException()
    {
        var legacyPath = PathFor("legacy.json");
        var targetPath = PathFor("config-as-directory");
        WriteLegacy(legacyPath, ValidLegacyJson);
        Directory.CreateDirectory(targetPath);

        var exception = Assert.Throws<ConfigException>(() =>
            CommandContext.Create(
                configPath: targetPath,
                legacyPath: legacyPath,
                hardware: new FakeHardware()));

        Assert.Contains(targetPath, exception.Message);
        Assert.Equal(ValidLegacyJson, File.ReadAllText(legacyPath));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task ConcurrentFirstRunsSerializeAndRecheckMigration()
    {
        var legacyPath = PathFor("legacy.json");
        var targetPath = PathFor("config.json");
        WriteLegacy(legacyPath, ValidLegacyJson);

        using var start = new ManualResetEventSlim();
        var migrations = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                start.Wait();
                return ConfigMigration.MigrateFileIfNeeded(legacyPath, targetPath);
            }))
            .ToArray();

        start.Set();
        var results = await Task.WhenAll(migrations);

        Assert.Single(results, result => result is not null);
        var config = ConfigStore.Load(targetPath);
        Assert.Equal(["Work"], config.Sources);
        Assert.Equal("1002", Assert.Single(config.Monitors).EdidSerial);
        Assert.Equal(ValidLegacyJson, File.ReadAllText(legacyPath));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.tmp"));
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static void WriteLegacy(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }
}
