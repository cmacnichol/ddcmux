using System.Security.Cryptography;
using System.Text.Json;

namespace DdcMux.Core;

/// <summary>An opaque content version captured while holding the config-file lock.</summary>
public sealed record ConfigVersion
{
    internal ConfigVersion(bool exists, string digest)
    {
        Exists = exists;
        Digest = digest;
    }

    public bool Exists { get; }

    internal string Digest { get; }
}

/// <summary>A parsed config and the exact on-disk version from which it was read.</summary>
public sealed record VersionedConfig(DdcMuxConfig Config, ConfigVersion Version);

public static class ConfigStore
{
    /// <summary>Where this tool keeps its config.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DdcMux", "config.json");

    /// <summary>The PowerShell module's config. Read for migration; never written.</summary>
    public static string LegacyPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ControlMyMonitorWrapper", "config.json");

    public static DdcMuxConfig Load(string path)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        return LoadForUpdateWhileLocked(path).Config;
    }

    /// <summary>
    /// Loads a config together with an opaque write precondition. The pair is captured under the
    /// same lock so setup can later refuse to overwrite a config that appeared or changed.
    /// </summary>
    public static VersionedConfig LoadForUpdate(string path)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        return LoadForUpdateWhileLocked(path);
    }

    /// <summary>Loads only input-switching fields and leaves settings profiles as opaque JSON.</summary>
    public static VersionedInputConfig LoadInputForUpdate(string path)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        return LoadInputForSnapshotPhase(path);
    }

    /// <summary>
    /// Reads only the input-switching projection without acquiring ConfigFileLock. Snapshot
    /// commands use this while their lock-order contract forbids config coordination and the
    /// opaque settings-profile payload must not affect monitor selection.
    /// </summary>
    internal static VersionedInputConfig LoadInputForSnapshotPhase(string path)
    {
        var snapshot = ReadForUpdateWhileLocked(path);
        if (snapshot.Bytes is null)
            return new VersionedInputConfig(new InputConfigDocument(4, [], null, [], null), snapshot.Version, null);

        try
        {
            var document = JsonSerializer.Deserialize(snapshot.Bytes, DdcMuxJsonContext.Default.InputConfigDocument)
                           ?? new InputConfigDocument(4, [], null, [], null);
            document = ConfigMigration.FromVersionThree(document);
            ValidateSharedFields(document.SchemaVersion, document.Sources, document.DesiredSource, document.Monitors);
            return new VersionedInputConfig(document, snapshot.Version, snapshot.Bytes);
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"'{path}' is not valid JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Loads and validates all configuration fields, including settings profiles.</summary>
    public static VersionedConfig LoadFullForUpdate(string path)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        return LoadFullForUpdateWhileLocked(path);
    }

    /// <summary>
    /// Loads and validates all configuration fields while the caller holds the config-file lock.
    /// </summary>
    internal static VersionedConfig LoadFullForUpdateWhileLocked(string path)
        => LoadFullForUpdateWithoutLock(path);

    /// <summary>
    /// Loads and validates the whole config without acquiring ConfigFileLock. This is for a
    /// hardware-locked phase where the lock-order contract forbids taking the config mutex.
    /// Atomic publication guarantees the reader observes either the old or new complete file.
    /// </summary>
    internal static VersionedConfig LoadFullForHardwarePhase(string path) =>
        LoadFullForUpdateWithoutLock(path);

    private static VersionedConfig LoadFullForUpdateWithoutLock(string path)
    {
        var snapshot = ReadForUpdateWhileLocked(path);
        if (snapshot.Bytes is null) return Missing();

        try
        {
            var config = JsonSerializer.Deserialize(snapshot.Bytes, DdcMuxJsonContext.Default.DdcMuxConfig)
                         ?? new DdcMuxConfig();
            config = ConfigMigration.FromVersionThree(config);
            ValidateSharedFields(config.SchemaVersion, config.Sources, config.DesiredSource, config.Monitors);
            SettingsConfigValidator.Validate(config);
            return new VersionedConfig(config, snapshot.Version);
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"'{path}' is not valid JSON: {ex.Message}", ex);
        }
    }

    private static VersionedConfig LoadForUpdateWhileLocked(string path)
    {
        var snapshot = ReadForUpdateWhileLocked(path);
        if (snapshot.Bytes is null) return Missing();

        try
        {
            var config = JsonSerializer.Deserialize(snapshot.Bytes, DdcMuxJsonContext.Default.DdcMuxConfig)
                         ?? new DdcMuxConfig();
            return new VersionedConfig(config, snapshot.Version);
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"'{path}' is not valid JSON: {ex.Message}", ex);
        }
    }

    private sealed record FileSnapshot(byte[]? Bytes, ConfigVersion Version);

    private static FileSnapshot ReadForUpdateWhileLocked(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                throw new ConfigException($"'{path}' is a directory, not a config file.");
        }
        catch (FileNotFoundException)
        {
            return new FileSnapshot(null, new ConfigVersion(false, ""));
        }
        catch (DirectoryNotFoundException)
        {
            return new FileSnapshot(null, new ConfigVersion(false, ""));
        }
        catch (ConfigException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConfigException($"Could not access '{path}': {ex.Message}", ex);
        }

        byte[] json;
        try { json = File.ReadAllBytes(path); }
        catch (Exception ex) { throw new ConfigException($"Could not read '{path}': {ex.Message}", ex); }
        return new FileSnapshot(json, new ConfigVersion(true, Convert.ToHexString(SHA256.HashData(json))));
    }

    private static VersionedConfig Missing() =>
        new(new DdcMuxConfig(), new ConfigVersion(exists: false, digest: ""));

    public static void Save(DdcMuxConfig config, string path)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        SaveWhileLocked(config, path);
    }

    /// <summary>
    /// Saves only when the target still matches a version returned by <see cref="LoadForUpdate"/>.
    /// The comparison and atomic publication happen under one config-file lock. The returned
    /// version identifies the exact payload published by this call, not any later replacement.
    /// </summary>
    public static ConfigVersion SaveIfUnchanged(
        DdcMuxConfig config,
        string path,
        ConfigVersion expectedVersion) =>
        SaveIfUnchanged(config, path, expectedVersion, afterPublishForTesting: null);

    /// <summary>Saves an input-view update without deserializing settings profiles.</summary>
    public static ConfigVersion SaveInputIfUnchanged(
        InputConfigDocument document,
        string path,
        ConfigVersion expectedVersion)
    {
        ValidateSharedFields(document.SchemaVersion, document.Sources, document.DesiredSource, document.Monitors);
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        var snapshot = ReadForUpdateWhileLocked(path);
        if (snapshot.Version != expectedVersion)
            throw ChangedDuringUpdate(path);

        var projection = document.SchemaVersion == 3
            ? document with { SettingsProfiles = null }
            : document;
        var payload = JsonSerializer.SerializeToUtf8Bytes(projection, DdcMuxJsonContext.Default.InputConfigDocument);
        return SavePayloadWhileLocked(payload, path, snapshot.Bytes);
    }

    // Test seam for the exact post-publication interleaving; production uses the public overload.
    internal static ConfigVersion SaveIfUnchanged(
        DdcMuxConfig config,
        string path,
        ConfigVersion expectedVersion,
        Action<string>? afterPublishForTesting)
    {
        using var configLock = ConfigFileLock.Acquire(path, TimeSpan.FromSeconds(30));
        var snapshot = ReadForUpdateWhileLocked(path);
        if (snapshot.Version != expectedVersion)
            throw ChangedDuringUpdate(path);

        var publishedVersion = SaveWhileLocked(config, path, snapshot.Bytes);
        afterPublishForTesting?.Invoke(Path.GetFullPath(path));
        return publishedVersion;
    }

    /// <summary>The caller must hold ConfigFileLock for this target.</summary>
    internal static ConfigVersion SaveWhileLocked(DdcMuxConfig config, string path)
        => SaveWhileLocked(config, path, ReadForUpdateWhileLocked(path).Bytes);

    private static ConfigVersion SaveWhileLocked(DdcMuxConfig config, string path, byte[]? replacedBytes)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            SerializationProjection(config),
            DdcMuxJsonContext.Default.DdcMuxConfig);
        return SavePayloadWhileLocked(payload, path, replacedBytes);
    }

    private static ConfigVersion SavePayloadWhileLocked(
        byte[] payload,
        string path,
        byte[]? replacedBytes)
    {
        string? tempPath = null;
        try
        {
            var targetPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(targetPath)
                            ?? throw new IOException($"Could not determine the directory for '{path}'.");
            Directory.CreateDirectory(directory);
            CreateVersionThreeBackupIfNeeded(replacedBytes, payload, targetPath, directory);

            var publishedVersion = new ConfigVersion(
                exists: true,
                Convert.ToHexString(SHA256.HashData(payload)));
            tempPath = Path.Combine(
                directory,
                $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

            // Publish with one same-volume rename so readers see either the old complete file or
            // the new complete file, never a truncated intermediate state.
            File.WriteAllBytes(tempPath, payload);
            PublishAtomically(tempPath, targetPath);
            tempPath = null;
            return publishedVersion;
        }
        catch (Exception ex) when (ex is not ConfigException)
        {
            throw new ConfigException($"Could not write '{path}': {ex.Message}", ex);
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Preserve the original write failure. A later save uses a unique temp name.
                }
            }
        }
    }

    private static void CreateVersionThreeBackupIfNeeded(
        byte[]? replacedBytes,
        byte[] payload,
        string targetPath,
        string directory)
    {
        if (replacedBytes is null ||
            !HasSchemaVersion(replacedBytes, 3) ||
            !HasSchemaVersion(payload, 4))
        {
            return;
        }

        var backupPath = Path.GetFullPath(ConfigMigration.Version3BackupPath(targetPath));
        if (File.Exists(backupPath))
            return;

        string? tempBackupPath = Path.Combine(
            directory,
            $".{Path.GetFileName(backupPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var backup = new FileStream(
                       tempBackupPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            {
                backup.Write(replacedBytes);
                backup.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(tempBackupPath, backupPath, overwrite: false);
                tempBackupPath = null;
            }
            catch (IOException) when (File.Exists(backupPath))
            {
                // A backup created outside the cooperative config lock wins unchanged.
            }
        }
        finally
        {
            if (tempBackupPath is not null)
            {
                try
                {
                    File.Delete(tempBackupPath);
                }
                catch
                {
                    // Preserve the original write failure. A later save uses a unique temp name.
                }
            }
        }
    }

    private static bool HasSchemaVersion(byte[] json, int expected)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var matchesExpectedVersion = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase))
                {
                    matchesExpectedVersion = property.Value.ValueKind == JsonValueKind.Number &&
                                             property.Value.TryGetInt32(out var value) &&
                                             value == expected;
                }
            }

            return matchesExpectedVersion;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ConfigException ChangedDuringUpdate(string path) => new(
        $"Configuration at '{path}' changed while this command was running, so its update was " +
        "not saved. Review the current file before trying again.");

    private static void ValidateSharedFields(
        int schemaVersion,
        List<string> sources,
        string? desiredSource,
        List<MonitorConfig> monitors)
    {
        if (schemaVersion is not (3 or 4))
            throw new ConfigException($"Unsupported configuration schema version '{schemaVersion}'.");
        if (sources is null || monitors is null)
            throw new ConfigException("Configuration sources and monitors must not be null.");

        var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (string.IsNullOrWhiteSpace(source) || !sourceNames.Add(source))
                throw new ConfigException("Configuration sources must be non-empty and unique case-insensitively.");
        }
        if (desiredSource is not null && !sourceNames.Contains(desiredSource))
            throw new ConfigException($"Desired source '{desiredSource}' is not configured.");

        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var serials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var monitor in monitors)
        {
            if (monitor is null || string.IsNullOrWhiteSpace(monitor.Alias) ||
                string.IsNullOrWhiteSpace(monitor.EdidSerial) || monitor.Inputs is null ||
                !aliases.Add(monitor.Alias) || !serials.Add(monitor.EdidSerial))
                throw new ConfigException("Configuration monitors must have unique aliases and EDID serials.");

            foreach (var input in monitor.Inputs)
            {
                if (input is null || (input.Label is not null && !sourceNames.Contains(input.Label)))
                    throw new ConfigException("Monitor inputs must refer to configured sources.");
            }
        }
    }

    private static DdcMuxConfig SerializationProjection(DdcMuxConfig config) =>
        config.SchemaVersion == 3
            ? new DdcMuxConfig
            {
                SchemaVersion = config.SchemaVersion,
                Sources = config.Sources,
                DesiredSource = config.DesiredSource,
                Monitors = config.Monitors,
                SettingsProfiles = null!
            }
            : config;

    private static void PublishAtomically(string tempPath, string targetPath)
    {
        const int attempts = 20;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, targetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException &&
                attempt < attempts &&
                File.Exists(tempPath) &&
                File.Exists(targetPath))
            {
                // Windows cannot replace a destination while a reader has it open. Reads are
                // brief, so retry the atomic rename rather than falling back to direct overwrite.
                Thread.Sleep(10);
            }
        }
    }
}
