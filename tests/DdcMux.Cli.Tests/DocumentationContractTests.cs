using DdcMux.Core;

namespace DdcMux.Cli.Tests;

/// <summary>
/// The supported product surface is ddcmux.exe. These tests fail if active documentation or any
/// runtime file starts presenting the retained legacy PowerShell module as an entry point again.
/// The legacy schema-v2 config path is deliberately not banned: the one-time migration reads it.
/// </summary>
public sealed class DocumentationContractTests
{
    private static readonly string[] LegacyInvocations =
    [
        "Import-Module",
        "CMM.ps1",
        "New-CMMShortcut",
        "Invoke-CMMProfile",
        "ControlMyMonitor.psm1",
        "ControlMyMonitor.psd1"
    ];

    [Theory]
    [InlineData("README.md")]
    [InlineData("Agent.md")]
    [InlineData("docs/usage.md")]
    public void ActiveDocumentationDoesNotPresentLegacyPowerShellAsAnEntryPoint(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

        Assert.Contains("ddcmux.exe", text, StringComparison.Ordinal);
        foreach (var invocation in LegacyInvocations)
        {
            Assert.DoesNotContain(invocation, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/usage.md")]
    public void ActiveDocumentationNamesTheNativeProfileCommands(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

        Assert.Contains("ddcmux profile", text, StringComparison.Ordinal);
        Assert.Contains("ddcmux profiles", text, StringComparison.Ordinal);
        Assert.Contains("New-DdcMuxProfileLauncher.ps1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NoRuntimeFileInvokesTheLegacyPowerShellImplementation()
    {
        var root = FindRepositoryRoot();
        var runtimeFiles = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "scripts"), "*.ps1", SearchOption.AllDirectories));

        foreach (var file in runtimeFiles)
        {
            var text = File.ReadAllText(file);
            foreach (var invocation in LegacyInvocations)
            {
                Assert.DoesNotContain(invocation, text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void AgentGuidanceDescribesAotCompatibleIdentityResolution()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Agent.md"));

        Assert.Contains("registry EDID", text, StringComparison.Ordinal);
        Assert.DoesNotContain("WmiMonitorID", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AgentGuidanceRoutesSerializedTypesToTheCorrectAotJsonContext()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "Agent.md"));

        Assert.Contains(
            "CLI output types must be registered with `CliJsonContext`",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            "configuration types must be registered with `DdcMuxJsonContext`",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReadmeQuickStartInvokesThePublishedExecutableWithoutAPathInstall()
    {
        var lines = File.ReadAllLines(Path.Combine(FindRepositoryRoot(), "README.md"));

        foreach (var command in new[]
                 {
                     @".\release\ddcmux.exe setup",
                     @".\release\ddcmux.exe",
                     @".\release\ddcmux.exe profile Work",
                     @".\release\ddcmux.exe profiles",
                     @".\release\ddcmux.exe status"
                 })
        {
            Assert.Contains(command, lines);
        }
    }

    [Fact]
    public void NativeUsageMarksLegacyAsHistoricalAndUnsupported()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs/usage.md"));

        Assert.Contains(
            "retained historical material and is not a supported entry point",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("remain available", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadmeDocumentsDeliberateWarningsAsSuccessful()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "README.md"));

        Assert.Contains("Deliberate non-failing warnings", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseGuideDocumentsTheStableTaggedReleaseProcedure()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs", "releasing.md"));

        foreach (var required in new[]
                 {
                     "<Version>1.0.0</Version>",
                     "git tag v1.0.0",
                     "git push origin v1.0.0",
                     "GitHub Release",
                     "release/ddcmux.exe"
                 })
        {
            Assert.Contains(required, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/usage.md")]
    public void ActiveDocumentationWarnsAboutTheHazardousRawHardOffEscapeHatch(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

        Assert.Contains("ddcmux set <monitor> D6 5", text, StringComparison.Ordinal);
        Assert.Contains("hazardous raw escape hatch", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("physical power cycling", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/usage.md")]
    public void ActiveDocumentationLinksToWhatWasTestedOnRealMonitors(string relativePath)
    {
        var root = FindRepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, relativePath));
        var support = File.ReadAllText(Path.Combine(root, "docs", "hardware-support.md"));

        Assert.Contains("hardware-support.md", text, StringComparison.Ordinal);
        Assert.Contains("| `settings ...`, `power ...`, `identify` | **No** |", support, StringComparison.Ordinal);
    }

    [Fact]
    public void UsageGuideListsEveryCatalogSettingAndMarksOnlyWritableOnesAsChangeable()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs/usage.md"));

        foreach (var setting in VcpSettingCatalog.All)
        {
            var row = $"| `{setting.Name}` | `{setting.Code:X2}` |";
            Assert.Contains(row, text, StringComparison.Ordinal);
            Assert.Equal(
                setting.WriteEnabled,
                text.Contains($"{row} Yes |", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PublicTextContainsNoLocalUserPaths()
    {
        var root = FindRepositoryRoot();
        var files = new[] { "docs", "scripts", "tools", "legacy" }
            .SelectMany(directory => Directory.EnumerateFiles(
                Path.Combine(root, directory), "*.*", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(root, "*.md"))
            .Where(path => Path.GetExtension(path) is ".md" or ".ps1" or ".psm1" or ".psd1");

        foreach (var file in files)
        {
            Assert.False(
                File.ReadAllText(file).Contains(@":\Users\", StringComparison.OrdinalIgnoreCase),
                $"'{file}' contains a local user path.");
        }
    }

    [Fact]
    public void ManagedPowerHelpExposesOnlyRecoverableActions()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "DdcMux.Cli", "Program.cs"));

        Assert.Contains("ddcmux power <on|off|toggle> <monitor|--all>", text, StringComparison.Ordinal);
        Assert.Contains("Raw `ddcmux set <monitor> D6 5` is hazardous", text, StringComparison.Ordinal);
        Assert.Contains("physical power cycling", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ddcmux power hard", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ddcmux power <action> <monitor> --value", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TopLevelHelpListsTheEntireManagedPhaseTwoSurfaceWithoutExcludedProductAreas()
    {
        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);

            var exit = Program.Run(["help"], _ => throw new InvalidOperationException("Help must not dispatch."));

            Assert.Equal((int)ExitCode.Ok, exit);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        var help = output.ToString();
        Assert.Contains("settings inspect|adjust|cycle|profiles|capture|apply|delete|export|diff|import", help, StringComparison.Ordinal);
        Assert.Contains("power on|off|toggle", help, StringComparison.Ordinal);
        Assert.Contains("identify", help, StringComparison.Ordinal);

        foreach (var excluded in new[]
                 {
                     "ddcmux power hard",
                     "ddcmux power <action> <monitor> --value",
                     "PowerShell module",
                     "scene",
                     "daemon",
                     "service",
                     "tray",
                     "hotkey",
                     "MCP",
                     "HTTP"
                 })
        {
            Assert.DoesNotContain(excluded, help, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void UsageGuideExplainsTheCompleteSafeSettingsContract()
    {
        var text = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "docs/usage.md"));

        foreach (var required in new[]
                 {
                     "ddcmux settings inspect <monitor|--all>",
                     "ddcmux settings capture <profile> <monitor|--all> <setting> [setting...]",
                     "ddcmux settings import <monitor|--all> <path> [--include-input]",
                     "ddcmux power <on|off|toggle> <monitor|--all>",
                     "ddcmux identify <monitor|--all> [--seconds <1-30>]",
                     "settings profile",
                     "input profile",
                     "schema v4",
                     "snapshot v1",
                     "EDID serial",
                     "friendly catalog name",
                     "brightness",
                     "inspect-only",
                     "--include-input",
                     "does not modify `config.json`",
                     "acknowledged but cannot be read-back verified",
                     "physical power cycling",
                     "default duration is three seconds",
                     "one JSON document",
                     "daemon",
                     "service",
                     "tray",
                     "hotkey",
                     "MCP",
                     "HTTP"
                 })
        {
            Assert.Contains(required, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("there is no second profile store", text, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ddcmux.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}
