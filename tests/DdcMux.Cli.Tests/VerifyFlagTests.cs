using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class VerifyFlagTests
{
    private const string Conflict = "--verify and --no-verify cannot be combined.";

    [Fact]
    public void CombiningVerifyAndNoVerifyIsAUsageErrorAndTouchesNoHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);
        var originalConsole = AnsiConsole.Console;

        try
        {
            AnsiConsole.Record();
            Capture(() => Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(["switch", "Work", "--verify", "--no-verify"], () => context)));

            Assert.Contains(Conflict, AnsiConsole.ExportText(), StringComparison.Ordinal);
            Assert.Equal(0, hardware.WriteCalls);
            Assert.Equal(0, hardware.ReadCalls);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    [Fact]
    public void ConflictUnderJsonEmitsOneParseableErrorDocument()
    {
        var context = ContextFor(FakeHardware.ThreeMonitorRig());

        var output = Capture(() => Assert.Equal(
            (int)ExitCode.ConfigError,
            Program.Run(["switch", "Work", "--no-verify", "--verify", "--json"], () => context)));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal(Conflict, json.RootElement.GetProperty("error").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void ExplicitVerifyRunsTheVerificationPath()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = ContextFor(hardware);

        try
        {
            Capture(() => Assert.Equal(
                (int)ExitCode.Ok,
                Program.Run(["switch", "Work", "--verify"], () => context)));

            Assert.True(hardware.ReadCalls > 0, "--verify must poll the panel after writing");
        }
        finally
        {
            File.Delete(context.ConfigPath);   // a successful switch persists desiredSource
        }
    }

    private static CommandContext ContextFor(FakeHardware hardware) => new(
        new DdcMuxConfig
        {
            Sources = { "Work" },
            Monitors =
            {
                new MonitorConfig
                {
                    Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                    Inputs = { new InputMapping { Value = 18, Label = "Work" } }
                }
            }
        },
        Path.Combine(Path.GetTempPath(), "ddcmux-verify-test-" + Guid.NewGuid().ToString("N") + ".json"),
        hardware);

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
