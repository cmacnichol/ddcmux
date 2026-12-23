using DdcMux.Core;

namespace DdcMux.Cli;

internal sealed record CommandPaths(string ConfigPath, string LegacyPath)
{
    internal const string ConfigPathEnvironmentVariable = "DDCMUX_CONFIG_PATH";
    internal const string LegacyPathEnvironmentVariable = "DDCMUX_LEGACY_CONFIG_PATH";
    private static readonly StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;

    internal static CommandPaths Resolve(
        Func<string, string?>? readEnvironmentVariable = null)
    {
        readEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        var configOverride = readEnvironmentVariable(ConfigPathEnvironmentVariable);
        var legacyOverride = readEnvironmentVariable(LegacyPathEnvironmentVariable);

        if (configOverride is null && legacyOverride is null)
        {
            return new CommandPaths(ConfigStore.DefaultPath, ConfigStore.LegacyPath);
        }

        if (string.IsNullOrWhiteSpace(configOverride)
            || string.IsNullOrWhiteSpace(legacyOverride))
        {
            throw new ConfigException(
                $"{ConfigPathEnvironmentVariable} and {LegacyPathEnvironmentVariable} must both be set to use runtime configuration path overrides.");
        }

        var configPath = NormalizeOverride(configOverride, ConfigPathEnvironmentVariable);
        var legacyPath = NormalizeOverride(legacyOverride, LegacyPathEnvironmentVariable);

        if (string.Equals(configPath, legacyPath, PathComparison))
        {
            throw new ConfigException(
                $"{ConfigPathEnvironmentVariable} and {LegacyPathEnvironmentVariable} must refer to different files.");
        }

        var applicationDataPath = Path.GetFullPath(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        if (IsWithin(configPath, applicationDataPath)
            || IsWithin(legacyPath, applicationDataPath))
        {
            throw new ConfigException(
                $"Runtime configuration path overrides must not point into the user's Application Data directory.");
        }

        var commonAncestor = FindCommonDirectoryAncestor(configPath, legacyPath);
        if (commonAncestor is null || IsVolumeRoot(commonAncestor))
        {
            throw new ConfigException(
                $"{ConfigPathEnvironmentVariable} and {LegacyPathEnvironmentVariable} must share a common ancestor below the volume root.");
        }

        return new CommandPaths(configPath, legacyPath);
    }

    private static string NormalizeOverride(string overridePath, string variableName)
    {
        if (IsDeviceNamespacePath(overridePath))
        {
            throw new ConfigException(
                $"{variableName} must not use a Windows device namespace path.");
        }

        if (!IsLocalDriveAbsolutePath(overridePath))
        {
            throw new ConfigException(
                $"{variableName} must use a local drive absolute path.");
        }

        if (!Path.IsPathFullyQualified(overridePath))
        {
            throw new ConfigException($"{variableName} must be a fully qualified path.");
        }

        try
        {
            return Path.GetFullPath(overridePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            throw new ConfigException(
                $"{variableName} must be a valid fully qualified path.",
                exception);
        }
    }

    private static bool IsDeviceNamespacePath(string path) =>
        path.Length >= 4
        && IsDirectorySeparator(path[0])
        && IsDirectorySeparator(path[1])
        && path[2] is '?' or '.'
        && IsDirectorySeparator(path[3]);

    private static bool IsLocalDriveAbsolutePath(string path) =>
        path.Length >= 3
        && IsAsciiLetter(path[0])
        && path[1] == ':'
        && IsDirectorySeparator(path[2]);

    private static bool IsAsciiLetter(char value) =>
        value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsDirectorySeparator(char value) => value is '\\' or '/';

    private static string? FindCommonDirectoryAncestor(string firstPath, string secondPath)
    {
        var candidate = Path.GetDirectoryName(firstPath);
        var secondDirectory = Path.GetDirectoryName(secondPath);

        while (!string.IsNullOrEmpty(candidate) && secondDirectory is not null)
        {
            if (IsWithin(secondDirectory, candidate))
            {
                return candidate;
            }

            var parent = Path.GetDirectoryName(candidate);
            if (string.Equals(parent, candidate, PathComparison))
            {
                break;
            }

            candidate = parent;
        }

        return null;
    }

    private static bool IsWithin(string path, string directory)
    {
        var normalizedPath = Path.TrimEndingDirectorySeparator(path);
        var normalizedDirectory = Path.TrimEndingDirectorySeparator(directory);

        return string.Equals(normalizedPath, normalizedDirectory, PathComparison)
            || normalizedPath.StartsWith(
                normalizedDirectory + Path.DirectorySeparatorChar,
                PathComparison);
    }

    private static bool IsVolumeRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is not null
            && string.Equals(
                Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(root),
                PathComparison);
    }
}
