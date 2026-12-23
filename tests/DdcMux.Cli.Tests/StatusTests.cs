using DdcMux.Core;
using DdcMux.TestSupport;
using Spectre.Console;

namespace DdcMux.Cli.Tests;

[CollectionDefinition("AnsiConsole", DisableParallelization = true)]
public sealed class AnsiConsoleCollection { }

[Collection("AnsiConsole")]
public class StatusTests
{
    private static DdcMuxConfig StatusConfig() => new()
    {
        Sources = { "Office [Dock", "Home" },
        Monitors =
        {
            new MonitorConfig { Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new() { Value = 17, Label = "Office [Dock" } } },
            new MonitorConfig { Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264,
                Inputs = { new() { Value = 15, Label = "Home" } } }
        }
    };

    private static CommandContext ContextFor(FakeHardware hw) =>
        new(StatusConfig(), Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), hw);

    [Fact]
    public void StatusReturnsPartialWithoutReadingHardwareWhenTheLockIsBusy()
    {
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var handle));
            using (handle)
            {
                acquired.Set();
                release.Wait();
            }
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));

        try
        {
            var exit = StatusCommand.Run(new ParsedArgs("status", [], false, false, false), ctx);

            Assert.Equal(ExitCode.Partial, exit);
            Assert.Equal(0, hw.EnumerateCalls);
            Assert.Equal(0, hw.ReadCalls);
        }
        finally
        {
            release.Set();
            owner.Join();
        }
    }

    [Fact]
    public void StatusEscapesConfiguredSourceLabelsAndKeepsFallbackMarkupInternal()
    {
        var originalConsole = AnsiConsole.Console;
        var hw = FakeHardware.ThreeMonitorRig();
        var ctx = ContextFor(hw);

        try
        {
            AnsiConsole.Record();
            var exception = Record.Exception(() =>
                StatusCommand.Run(new ParsedArgs("status", [], false, false, false), ctx));
            var output = AnsiConsole.ExportText();

            Assert.Null(exception);
            Assert.Contains("Office [Dock", output);
            Assert.Contains("no alias", output);
            Assert.DoesNotContain("[dim]no alias[/]", output);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }
}
