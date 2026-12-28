using System.Xml.Linq;

namespace DdcMux.Cli.Tests;

public sealed class BuildContractTests
{
    [Fact]
    public void CliProjectDefinesStableReleaseVersionMetadata()
    {
        var repositoryRoot = FindRepositoryRoot();
        var projectPath = Path.Combine(repositoryRoot, "src", "DdcMux.Cli", "DdcMux.Cli.csproj");
        var project = XDocument.Load(projectPath);

        var version = Assert.Single(project.Descendants("Version")).Value.Trim();

        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        Assert.Equal("$(Version).0", Assert.Single(project.Descendants("AssemblyVersion")).Value.Trim());
        Assert.Equal("$(Version).0", Assert.Single(project.Descendants("FileVersion")).Value.Trim());
        Assert.Equal("$(Version)", Assert.Single(project.Descendants("InformationalVersion")).Value.Trim());
        Assert.Equal(
            "false",
            Assert.Single(project.Descendants("IncludeSourceRevisionInInformationalVersion")).Value.Trim());
    }

    [Fact]
    public void CliProjectEmbedsTheRepositoryDdcMuxIcon()
    {
        var repositoryRoot = FindRepositoryRoot();
        var projectPath = Path.Combine(repositoryRoot, "src", "DdcMux.Cli", "DdcMux.Cli.csproj");
        var project = XDocument.Load(projectPath);

        var icon = Assert.Single(project.Descendants("ApplicationIcon")).Value.Trim();

        Assert.Equal(@"Assets\ddcmux.ico", icon);
        Assert.True(File.Exists(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectPath)!, icon))));
        Assert.Empty(Directory.EnumerateFiles(repositoryRoot, "ddcmux.ico", SearchOption.TopDirectoryOnly));

        var copyTarget = Assert.Single(
            project.Descendants("Target"),
            target => target.Attribute("Name")?.Value == "CopyReleaseExecutable");
        Assert.Equal("Publish", copyTarget.Attribute("AfterTargets")?.Value);

        var releaseCopy = Assert.Single(copyTarget.Descendants("Copy"));
        Assert.Equal("$(PublishDir)ddcmux.exe", releaseCopy.Attribute("SourceFiles")?.Value);
        Assert.Equal(
            @"$(MSBuildProjectDirectory)\..\..\release\ddcmux.exe",
            releaseCopy.Attribute("DestinationFiles")?.Value);
    }

    /// <summary>Otherwise a DLL planted beside ddcmux.exe is loaded in place of the Windows one.</summary>
    [Fact]
    public void CliProjectLimitsStartupDllLoadingToSystem32()
    {
        var project = XDocument.Load(Path.Combine(
            FindRepositoryRoot(), "src", "DdcMux.Cli", "DdcMux.Cli.csproj"));

        Assert.Contains(
            project.Descendants("LinkerArg"),
            argument => argument.Attribute("Include")?.Value == "/DEPENDENTLOADFLAG:0x800");
    }

    /// <summary>A package added to the executable needs its license notice added too.</summary>
    [Fact]
    public void ThirdPartyNoticesCoverEveryShippedPackage()
    {
        var repositoryRoot = FindRepositoryRoot();
        var notices = File.ReadAllText(Path.Combine(repositoryRoot, "THIRD-PARTY-NOTICES.txt"));
        var packages = Directory
            .EnumerateFiles(Path.Combine(repositoryRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .SelectMany(path => XDocument.Load(path).Descendants("PackageReference"))
            .Select(reference => reference.Attribute("Include")!.Value)
            .ToArray();

        Assert.NotEmpty(packages);
        Assert.All(packages, package => Assert.Contains(package, notices, StringComparison.Ordinal));
        Assert.Contains(".NET runtime and libraries", notices, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseWorkflowPublishesOnlyValidatedVersionTags()
    {
        var repositoryRoot = FindRepositoryRoot();
        var workflowPath = Path.Combine(repositoryRoot, ".github", "workflows", "release.yml");
        Assert.True(File.Exists(workflowPath), $"Release workflow not found at '{workflowPath}'.");

        var workflow = File.ReadAllText(workflowPath).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.DoesNotContain("$tag = '${{ github.ref_name }}'", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("gh release create '${{ github.ref_name }}'", workflow, StringComparison.Ordinal);

        var checkoutStart = workflow.IndexOf("- name: Check out release commit", StringComparison.Ordinal);
        var setupStart = workflow.IndexOf("- name: Set up .NET 10", StringComparison.Ordinal);
        Assert.True(checkoutStart >= 0 && setupStart > checkoutStart);
        var checkoutStep = workflow[checkoutStart..setupStart];
        Assert.Contains("with:\n          persist-credentials: false", checkoutStep, StringComparison.Ordinal);

        var validationStart = workflow.IndexOf("- name: Validate release tag and project version", StringComparison.Ordinal);
        var restoreStart = workflow.IndexOf("- name: Restore", StringComparison.Ordinal);
        Assert.True(validationStart >= 0 && restoreStart > validationStart);
        var validationStep = workflow[validationStart..restoreStart];
        Assert.Contains("env:\n          RELEASE_TAG: ${{ github.ref_name }}", validationStep, StringComparison.Ordinal);
        Assert.Contains("$tag = $env:RELEASE_TAG", validationStep, StringComparison.Ordinal);

        foreach (var required in new[]
                 {
                     "- 'v*.*.*'",
                     "workflow_dispatch:",
                     "$env:GITHUB_REF -ne 'refs/heads/main'",
                     "$tag = \"v$projectVersion\"",
                     "contents: write",
                     "runs-on: windows-latest",
                     "actions/checkout@v6",
                     "actions/setup-dotnet@v6",
                     "dotnet-version: '10.0.x'",
                     @"^v(?<version>\d+\.\d+\.\d+)$",
                     "$projectVersion -ne $releaseVersion",
                     "dotnet restore ddcmux.sln",
                     "dotnet test ddcmux.sln -c Release --no-restore",
                     "dotnet publish src/DdcMux.Cli/DdcMux.Cli.csproj -c Release --no-restore",
                     "release/ddcmux.exe",
                     ".VersionInfo",
                     "FileVersion",
                     "ProductVersion",
                     "gh release create",
                     "--verify-tag",
                     "--generate-notes"
                 })
        {
            Assert.Contains(required, workflow, StringComparison.Ordinal);
        }

        var metadataGate = workflow.IndexOf("Verify executable metadata", StringComparison.Ordinal);
        var releaseCreation = workflow.IndexOf("Create GitHub Release", StringComparison.Ordinal);
        var tagCreation = workflow.IndexOf("- name: Create release tag", StringComparison.Ordinal);
        Assert.True(metadataGate >= 0 && tagCreation > metadataGate && releaseCreation > tagCreation);
        var releaseStep = workflow[releaseCreation..];
        Assert.Contains(
            "gh release create $env:RELEASE_TAG 'release/ddcmux.exe' 'THIRD-PARTY-NOTICES.txt' --verify-tag --generate-notes",
            releaseStep,
            StringComparison.Ordinal);
        Assert.DoesNotContain("git commit", workflow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("git push", workflow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pull_request:", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void CiWorkflowTestsPullRequestsWithoutHardwareOrWriteAccess()
    {
        var workflow = File.ReadAllText(
            Path.Combine(FindRepositoryRoot(), ".github", "workflows", "ci.yml"));

        foreach (var required in new[]
                 {
                     "pull_request:",
                     "contents: read",
                     "dotnet test ddcmux.sln -c Release",
                     "dotnet publish src/DdcMux.Cli/DdcMux.Cli.csproj -c Release",
                     "./tests/New-DdcMuxProfileLauncher.Tests.ps1",
                     "./tests/Register-DdcMuxResumeTask.Tests.ps1"
                 })
        {
            Assert.Contains(required, workflow, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("DDCMUX_RUN_HARDWARE_TESTS:", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain(": write", workflow, StringComparison.Ordinal);
        Assert.DoesNotContain("pull_request_target", workflow, StringComparison.Ordinal);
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
