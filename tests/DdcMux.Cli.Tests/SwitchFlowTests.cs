using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public class SwitchFlowTests
{
    private static DdcMuxConfig RigConfig() => new()
    {
        Sources = { "Home", "Work" },
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new() { Value = 17, Label = "Home" }, new() { Value = 18, Label = "Work" } } },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
                Inputs = { new() { Value = 15, Label = "Home" }, new() { Value = 18, Label = "Work" } } },
            new MonitorConfig { Alias = "Main", EdidSerial = "DEMO000001", Model = "Odyssey G95NC", Uid = 256,
                Inputs = { new() { Value = 15, Label = "Home" }, new() { Value = 17, Label = "Work" } } }
        }
    };

    private static CommandContext ContextFor(FakeHardware hw, DdcMuxConfig? cfg = null)
        => new(cfg ?? RigConfig(), Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), hw);

    private static void SetAllPanelsAbsent(FakeHardware hw)
    {
        hw.PanelBySerial("1002").Absent = true;
        hw.PanelBySerial("1001").Absent = true;
        hw.PanelBySerial("DEMO000001").Absent = true;
    }

    private static DdcMuxConfig RigConfigWithNoWorkOnMain()
    {
        var config = RigConfig();
        config.FindByAlias("Main")!.Inputs.RemoveAll(input => input.Label == "Work");
        return config;
    }

    private static DdcMuxConfig RigConfigWithNoWorkMappings()
    {
        var config = RigConfig();
        foreach (var monitor in config.Monitors)
            monitor.Inputs.RemoveAll(input => input.Label == "Work");
        return config;
    }

    private static DdcMuxConfig RigConfigWithSerialCollisions()
    {
        var config = RigConfig();
        config.Monitors.Add(new MonitorConfig
        {
            Alias = "DuplicateA", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 15, Label = "Work" } }
        });
        config.Monitors.Add(new MonitorConfig
        {
            Alias = "DuplicateB", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
            Inputs = { new() { Value = 16, Label = "Work" } }
        });
        return config;
    }

    [Fact]
    public void ApplyingASourceSetsEveryMonitorAndRecordsIntent()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        var report = SwitchFlow.Apply(ctx, "Work", verify: true, skipUnchanged: false);

        Assert.False(report.AnyFailed);
        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
        Assert.Equal(17u, hw.PanelBySerial("DEMO000001").Values[VcpCode.InputSelect]);
        Assert.Equal("Work", ctx.Config.DesiredSource);
    }

    [Fact]
    public void SwitchReportsConfiguredMonitorWithNoTargetSourceMapping()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw, RigConfigWithNoWorkOnMain());

        var report = SwitchFlow.Apply(ctx, "Work", verify: true, skipUnchanged: false);

        Assert.Equal(3, report.Results.Count);
        Assert.Equal(SwitchOutcome.NotMapped,
            report.Results.Single(result => result.Alias == "Main").Outcome);
        Assert.True(report.AnyWarned);
        Assert.False(report.AnyFailed);
        Assert.Equal(ExitCode.Ok, Reporter.ExitCodeFor(report));
        Assert.Equal(2, hw.WriteCalls);
        Assert.Equal(15u, hw.PanelBySerial("DEMO000001").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void SwitchJsonSerializesNotMappedOutcome()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw, RigConfigWithNoWorkOnMain());
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var errors = new StringWriter();

        try
        {
            Console.SetOut(output);
            Console.SetError(errors);

            var exit = SwitchCommand.Run(
                new ParsedArgs("switch", ["Work"], NoVerify: false, Json: true, Help: false), ctx);

            Assert.Equal(ExitCode.Ok, exit);
            using var json = JsonDocument.Parse(output.ToString());
            var results = json.RootElement.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(3, results.Length);
            Assert.Equal("NotMapped", results.Single(result =>
                result.GetProperty("alias").GetString() == "Main").GetProperty("outcome").GetString());
            Assert.Equal("", errors.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void SwitchWithOnlyUnmappedAliasesReturnsOkWithoutWritesAndReportsEveryAliasInJson()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = RigConfigWithNoWorkMappings();
        var ctx = ContextFor(hardware, config);
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var errors = new StringWriter();

        try
        {
            Console.SetOut(output);
            Console.SetError(errors);

            var exit = SwitchCommand.Run(
                new ParsedArgs("switch", ["Work"], NoVerify: false, Json: true, Help: false), ctx);

            Assert.Equal(ExitCode.Ok, exit);
            Assert.Equal(0, hardware.WriteCalls);
            using var json = JsonDocument.Parse(output.ToString());
            var results = json.RootElement.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(config.Monitors.Select(monitor => monitor.Alias).Order(),
                results.Select(result => result.GetProperty("alias").GetString()).Order());
            Assert.All(results, result => Assert.Equal("NotMapped",
                result.GetProperty("outcome").GetString()));
            Assert.Equal("", errors.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void SwitchReportAccountsForEveryConfiguredAliasWhenSerialsCollide()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = RigConfigWithSerialCollisions();
        var report = SwitchFlow.Apply(
            ContextFor(hardware, config),
            "Work",
            verify: false,
            skipUnchanged: false);

        Assert.Equal(config.Monitors.Count, report.Results.Count);
        Assert.Equal(
            config.Monitors.Select(monitor => monitor.Alias).Order(),
            report.Results.Select(result => result.Alias).Order());
        Assert.All(
            report.Results.Where(result => result.Alias.StartsWith("Duplicate", StringComparison.Ordinal)),
            result => Assert.Equal("Collision", result.Outcome.ToString()));
        Assert.True(report.AnyWarned);
        Assert.False(report.AnyFailed);
        Assert.Equal(ExitCode.Ok, Reporter.ExitCodeFor(report));
        Assert.Equal(3, hardware.WriteCalls);
    }

    [Fact]
    public void SwitchJsonAccountsForEveryConfiguredAliasWhenSerialsCollide()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = RigConfigWithSerialCollisions();
        var ctx = ContextFor(hardware, config);
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var errors = new StringWriter();

        try
        {
            Console.SetOut(output);
            Console.SetError(errors);

            var exit = SwitchCommand.Run(
                new ParsedArgs("switch", ["Work"], NoVerify: true, Json: true, Help: false),
                ctx);

            Assert.Equal(ExitCode.Ok, exit);
            using var json = JsonDocument.Parse(output.ToString());
            var results = json.RootElement.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(config.Monitors.Count, results.Length);
            Assert.Equal(
                config.Monitors.Select(monitor => monitor.Alias).Order(),
                results.Select(result => result.GetProperty("alias").GetString()!).Order());
            Assert.All(
                results.Where(result => result.GetProperty("alias").GetString()!
                    .StartsWith("Duplicate", StringComparison.Ordinal)),
                result => Assert.Equal(
                    "Collision",
                    result.GetProperty("outcome").GetString()));
            Assert.Equal(3, hardware.WriteCalls);
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void HumanSwitchReportShowsCollidingAliasesAsRows()
    {
        var originalConsole = AnsiConsole.Console;
        var hardware = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hardware, RigConfigWithSerialCollisions());

        try
        {
            AnsiConsole.Record();
            Reporter.UseJson = false;

            var exit = SwitchCommand.Run(
                new ParsedArgs("switch", ["Work"], NoVerify: true, Json: false, Help: false),
                ctx);

            Assert.Equal(ExitCode.Ok, exit);
            var output = AnsiConsole.ExportText();
            Assert.Matches(@"DuplicateA\s+│\s+60\s+│\s+15\s+│\s+configuration collision", output);
            Assert.Matches(@"DuplicateB\s+│\s+60\s+│\s+16\s+│\s+configuration collision", output);
            Assert.Equal(3, hardware.WriteCalls);
        }
        finally
        {
            Reporter.UseJson = false;
            AnsiConsole.Console = originalConsole;
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void TogglingFromHomeSelectsWork()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        var report = ToggleFlow.Toggle(ctx, "Home", "Work", verify: true);

        Assert.False(report.AnyFailed);
        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
        Assert.Equal("Work", ctx.Config.DesiredSource);
    }

    [Fact]
    public void TogglingTwiceReturnsToTheStartingSource()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        ToggleFlow.Toggle(ctx, "Home", "Work", verify: true);
        Assert.Equal(18u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);

        ToggleFlow.Toggle(ctx, "Home", "Work", verify: true);
        Assert.Equal(17u, hw.PanelBySerial("1002").Values[VcpCode.InputSelect]);
    }

    [Fact]
    public void TogglingFromNeitherSourceDefaultsToTheFirst()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").Values[VcpCode.InputSelect] = 16;
        var ctx = ContextFor(hw);

        ToggleFlow.Toggle(ctx, "Home", "Work", verify: true);

        Assert.Equal("Home", ctx.Config.DesiredSource);
    }

    [Fact]
    public void ToggleReadsOnlyOneMonitorWhenThatIsEnough()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        ToggleFlow.Toggle(ctx, "Home", "Work", verify: false);

        Assert.Equal(1, hw.ReadCalls);
    }

    [Fact]
    public void ToggleFallsBackToMoreReadsWhenTheFirstMonitorCannotBeRead()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").ReadsToFail = 50;
        var ctx = ContextFor(hw);

        ToggleFlow.Toggle(ctx, "Home", "Work", verify: false);

        Assert.True(hw.ReadCalls > 1, "must try another monitor rather than guessing");
        Assert.Equal("Work", ctx.Config.DesiredSource);
    }

    [Theory]
    [InlineData("Typo", "Work")]
    [InlineData("Home", "Typo")]
    public void ToggleRejectsEitherUnknownSourceBeforeReadingHardware(string sourceA, string sourceB)
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        Assert.Throws<SwitchPlanException>(() => ToggleFlow.Toggle(ctx, sourceA, sourceB, verify: false));

        Assert.Equal(0, hw.ReadCalls);
        Assert.Equal(0, hw.WriteCalls);
    }

    [Fact]
    public void ToggleDoesNotWriteWhenEveryCandidateReadFails()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        hw.PanelBySerial("1002").ReadsToFail = 50;
        hw.PanelBySerial("1001").ReadsToFail = 50;
        hw.PanelBySerial("DEMO000001").ReadsToFail = 50;
        var ctx = ContextFor(hw);

        var report = ToggleFlow.Toggle(ctx, "Home", "Work", verify: false);

        Assert.True(report.AnyFailed);
        Assert.Equal(0, hw.WriteCalls);
        Assert.Null(ctx.Config.DesiredSource);
    }

    [Fact]
    public void SwitchWithNoHardwarePersistsTheCanonicalDesiredSourceAndReturnsNoHardware()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        SetAllPanelsAbsent(hw);
        var ctx = ContextFor(hw);

        try
        {
            var exit = SwitchCommand.Run(new ParsedArgs("switch", ["work"], false, false, false), ctx);

            Assert.Equal(ExitCode.NoHardware, exit);
            Assert.Equal("Work", ConfigStore.Load(ctx.ConfigPath).DesiredSource);
            Assert.Equal(0, hw.WriteCalls);
        }
        finally
        {
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void ToggleWithNoHardwareDefaultsToTheFirstSourceAndReturnsNoHardware()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        SetAllPanelsAbsent(hw);
        var ctx = ContextFor(hw);

        try
        {
            var exit = ToggleCommand.Run(new ParsedArgs("toggle", ["home", "work"], false, false, false), ctx);

            Assert.Equal(ExitCode.NoHardware, exit);
            Assert.Equal("Home", ConfigStore.Load(ctx.ConfigPath).DesiredSource);
            Assert.Equal(0, hw.ReadCalls);
            Assert.Equal(0, hw.WriteCalls);
        }
        finally
        {
            File.Delete(ctx.ConfigPath);
        }
    }

    [Fact]
    public void NoVerifyPerformsNoVerificationReads()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        SwitchFlow.Apply(ctx, "Work", verify: false, skipUnchanged: false);

        Assert.Equal(0, hw.ReadCalls);
        Assert.Equal(3, hw.WriteCalls);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("reconcile")]
    public void AFailedSaveIsReportedNextToTheSwitchResultNotInsteadOfIt(string command)
    {
        var hw = FakeHardware.ThreeMonitorRig();
        // A directory at the config path makes the save fail after the panels were written.
        var path = Path.Combine(Path.GetTempPath(), $"ddcmux-save-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        var ctx = new CommandContext(RigConfig(), path, hw);
        var args = new ParsedArgs(command, ["Work"], false, Json: true, false);
        var (originalOut, originalError, originalJson) = (Console.Out, Console.Error, Reporter.UseJson);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        ExitCode exit;
        try
        {
            Reporter.UseJson = true;
            Console.SetOut(stdout);
            Console.SetError(stderr);
            exit = command == "switch"
                ? SwitchCommand.Run(args, ctx)
                : ReconcileCommand.Run(args, ctx);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Reporter.UseJson = originalJson;
            Directory.Delete(path);
        }

        Assert.Equal(ExitCode.Partial, exit);
        using var json = JsonDocument.Parse(stdout.ToString());
        Assert.All(
            json.RootElement.GetProperty("results").EnumerateArray(),
            row => Assert.Equal("Applied", row.GetProperty("outcome").GetString()));
        Assert.Contains("desired source was not saved", stderr.ToString());
        Assert.Equal(17u, hw.PanelBySerial("DEMO000001").Values[VcpCode.InputSelect]);
    }
}
