using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class ProfileCommandTests
{
    [Fact]
    public void ProfileAndSwitchProduceEquivalentMonitorOutcomes()
    {
        var viaSwitch = Run(context => SwitchCommand.Run(JsonArgs("switch", "Work"), context));
        var viaProfile = Run(context => ProfileCommand.Run(JsonArgs("profile", "Work"), context));

        Assert.Equal(ExitCode.Ok, viaSwitch.Exit);
        Assert.Equal(viaSwitch.Exit, viaProfile.Exit);
        Assert.Equal(viaSwitch.InputValues, viaProfile.InputValues);
        Assert.Equal(viaSwitch.DesiredSource, viaProfile.DesiredSource);

        // Same per-monitor accounting, not merely the same exit code.
        Assert.Equal(Outcomes(viaSwitch.Stdout), Outcomes(viaProfile.Stdout));
    }

    /// <summary>Every reported (alias, vcp, target, outcome) row, ordered so it compares stably.</summary>
    private static IReadOnlyList<string> Outcomes(string json)
    {
        using var document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.GetProperty("results").EnumerateArray()
                .Select(result => string.Join(
                    '|',
                    result.GetProperty("alias").GetString(),
                    result.GetProperty("vcp").GetString(),
                    result.GetProperty("target").GetUInt32(),
                    result.GetProperty("outcome").GetString()))
                .Order()
        ];
    }

    [Fact]
    public void ProfileRecordsTheDesiredTargetSoReconcileCanUseIt()
    {
        var outcome = Run(context => ProfileCommand.Run(JsonArgs("profile", "Work"), context));

        Assert.Equal("Work", outcome.DesiredSource);
    }

    [Fact]
    public void ProfileMatchesTheConfiguredLabelCaseInsensitivelyAndPersistsItsCanonicalCasing()
    {
        var outcome = Run(context => ProfileCommand.Run(JsonArgs("profile", "work"), context));

        Assert.Equal(ExitCode.Ok, outcome.Exit);
        Assert.Equal("Work", outcome.DesiredSource);
    }

    [Theory]
    [MemberData(nameof(InvalidOperandSets))]
    public void ProfileRequiresExactlyOneName(string[] operands)
    {
        var outcome = Run(context => ProfileCommand.Run(
            new ParsedArgs("profile", operands, NoVerify: false, Json: true, Help: false),
            context));

        Assert.Equal(ExitCode.ConfigError, outcome.Exit);
        using var json = JsonDocument.Parse(outcome.Stdout);
        Assert.Equal("Usage: ddcmux profile <name>", json.RootElement.GetProperty("error").GetString());
    }

    public static IEnumerable<object[]> InvalidOperandSets =>
    [
        [Array.Empty<string>()],
        [new[] { "Work", "Home" }]
    ];

    [Fact]
    public void AnUnknownProfileNameIsAConfigErrorThatNamesTheKnownProfiles()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);

        var output = Capture(() => Assert.Equal(
            (int)ExitCode.ConfigError,
            Program.Run(["profile", "Typo", "--json"], () => context)));

        using var json = JsonDocument.Parse(output.Stdout);
        var error = json.RootElement.GetProperty("error").GetString()!;
        Assert.Contains("Unknown source 'Typo'", error, StringComparison.Ordinal);
        Assert.Contains("'Work'", error, StringComparison.Ordinal);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void ProfileWithNoVerifyPerformsNoVerificationReads()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);

        try
        {
            Capture(() => Assert.Equal(
                ExitCode.Ok,
                ProfileCommand.Run(
                    new ParsedArgs("profile", ["Work"], NoVerify: true, Json: false, Help: false),
                    context)));

            Assert.Equal(0, hardware.ReadCalls);
            Assert.Equal(2, hardware.WriteCalls);   // TopLeft -> 18, Main -> 17
        }
        finally
        {
            File.Delete(context.ConfigPath);
        }
    }

    [Fact]
    public void ProfileWithExplicitVerifyPollsThePanel()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);

        try
        {
            Capture(() => Assert.Equal(
                ExitCode.Ok,
                ProfileCommand.Run(
                    new ParsedArgs("profile", ["Work"], NoVerify: false, Json: false, Help: false, Verify: true),
                    context)));

            Assert.True(hardware.ReadCalls > 0, "--verify must poll the panel after writing");
        }
        finally
        {
            File.Delete(context.ConfigPath);
        }
    }

    [Fact]
    public void ProfileWithNoConfiguredSourcesRoutesToSetupInsteadOfAnUnknownSourceError()
    {
        var context = new CommandContext(
            new DdcMuxConfig(),
            Path.Combine(Path.GetTempPath(), "ddcmux-profile-empty-" + Guid.NewGuid().ToString("N") + ".json"),
            FakeHardware.ThreeMonitorRig());

        var output = Capture(() => Assert.Equal(
            (int)ExitCode.ConfigError,
            Program.Run(["profile", "Work", "--json"], () => context)));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Contains(
            "ddcmux setup",
            json.RootElement.GetProperty("error").GetString()!,
            StringComparison.Ordinal);
    }

    private static ParsedArgs JsonArgs(string command, params string[] operands) =>
        new(command, operands, NoVerify: false, Json: true, Help: false);

    private static DdcMuxConfig RigConfig() => new()
    {
        Sources = { "Home", "Work" },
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
                           new InputMapping { Value = 17, Label = "Work" } }
            }
        }
    };

    private static CommandContext ContextFor(FakeHardware hardware) => new(
        RigConfig(),
        Path.Combine(Path.GetTempPath(), "ddcmux-profile-test-" + Guid.NewGuid().ToString("N") + ".json"),
        hardware);

    /// <summary>Runs one command against a fresh identical rig and snapshots everything it changed.</summary>
    private static RunOutcome Run(Func<CommandContext, ExitCode> command)
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);
        var exit = ExitCode.Ok;
        var captured = Capture(() => exit = command(context));

        try
        {
            return new RunOutcome(
                exit,
                captured.Stdout,
                context.Config.DesiredSource,
                [.. context.Config.Monitors.Select(monitor =>
                    (monitor.Alias, hardware.PanelBySerial(monitor.EdidSerial).Values[VcpCode.InputSelect]))]);
        }
        finally
        {
            File.Delete(context.ConfigPath);
        }
    }

    private sealed record RunOutcome(
        ExitCode Exit,
        string Stdout,
        string? DesiredSource,
        IReadOnlyList<(string Alias, uint Value)> InputValues);

    private static CapturedOutput Capture(Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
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
