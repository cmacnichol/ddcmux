using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class ProfilesCommandTests
{
    [Fact]
    public void JsonListsEveryProfileInCycleOrderWithItsMappedMonitorCount()
    {
        var output = Capture(json: true, () => Assert.Equal(
            ExitCode.Ok,
            ProfilesCommand.Run(Args(json: true), ContextFor(RigConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal("Home", json.RootElement.GetProperty("desiredSource").GetString());

        var profiles = json.RootElement.GetProperty("profiles").EnumerateArray().ToArray();
        Assert.Equal(["Home", "Work"], profiles.Select(p => p.GetProperty("name").GetString()));
        Assert.Equal([1, 2], profiles.Select(p => p.GetProperty("cycleOrder").GetInt32()));
        Assert.Equal([2, 1], profiles.Select(p => p.GetProperty("mappedMonitors").GetInt32()));
        Assert.True(profiles[0].GetProperty("desired").GetBoolean());
        Assert.False(profiles[1].GetProperty("desired").GetBoolean());
        Assert.Equal("", output.Stderr);
    }

    [Fact]
    public void ReportedCycleOrderIsTheOrderBareDdcMuxActuallyFollows()
    {
        var config = RigConfig();
        var output = Capture(json: true, () => Assert.Equal(
            ExitCode.Ok,
            ProfilesCommand.Run(Args(json: true), ContextFor(config))));

        using var json = JsonDocument.Parse(output.Stdout);
        var names = json.RootElement.GetProperty("profiles").EnumerateArray()
            .OrderBy(p => p.GetProperty("cycleOrder").GetInt32())
            .Select(p => p.GetProperty("name").GetString()!)
            .ToArray();

        var planner = new SwitchPlanner(
            new MonitorResolver(FakeHardware.ThreeMonitorRig(), config), config);
        Assert.Equal(names[1], planner.NextSource(names[0]));
        Assert.Equal(names[0], planner.NextSource(names[^1]));   // wraps
    }

    [Fact]
    public void HumanOutputNamesEveryProfile()
    {
        var originalConsole = AnsiConsole.Console;

        try
        {
            AnsiConsole.Record();

            Assert.Equal(
                ExitCode.Ok,
                ProfilesCommand.Run(Args(json: false), ContextFor(RigConfig())));

            var output = AnsiConsole.ExportText();
            Assert.Contains("Home", output, StringComparison.Ordinal);
            Assert.Contains("Work", output, StringComparison.Ordinal);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void AnUnconfiguredMachineReportsAConfigErrorRatherThanAnEmptyList()
    {
        var output = Capture(json: true, () => Assert.Equal(
            ExitCode.ConfigError,
            ProfilesCommand.Run(Args(json: true), ContextFor(new DdcMuxConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal(
            "No input profiles are configured. Run 'ddcmux setup'.",
            json.RootElement.GetProperty("error").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void ProfilesTakesNoOperands()
    {
        var output = Capture(json: true, () => Assert.Equal(
            ExitCode.ConfigError,
            ProfilesCommand.Run(
                new ParsedArgs("profiles", ["Work"], NoVerify: false, Json: true, Help: false),
                ContextFor(RigConfig()))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal("Usage: ddcmux profiles", json.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void ListingProfilesNeverTouchesHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Capture(json: true, () => ProfilesCommand.Run(
            Args(json: true),
            new CommandContext(RigConfig(), TempConfigPath(), hardware)));

        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    private static ParsedArgs Args(bool json) =>
        new("profiles", [], NoVerify: false, Json: json, Help: false);

    private static DdcMuxConfig RigConfig() => new()
    {
        Sources = { "Home", "Work" },
        DesiredSource = "Home",
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new InputMapping { Value = 17, Label = "Home" },
                           new InputMapping { Value = 18, Label = "Work" } }
            },
            new MonitorConfig
            {
                Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256,
                Inputs = { new InputMapping { Value = 15, Label = "Home" },
                           new InputMapping { Value = 16, Label = null } }
            }
        }
    };

    private static string TempConfigPath() =>
        Path.Combine(Path.GetTempPath(), "ddcmux-profiles-test-" + Guid.NewGuid().ToString("N") + ".json");

    private static CommandContext ContextFor(DdcMuxConfig config) =>
        new(config, TempConfigPath(), FakeHardware.ThreeMonitorRig());

    private static CapturedOutput Capture(bool json, Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Reporter.UseJson = json;
            action();
            return new CapturedOutput(stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record CapturedOutput(string Stdout, string Stderr);
}
