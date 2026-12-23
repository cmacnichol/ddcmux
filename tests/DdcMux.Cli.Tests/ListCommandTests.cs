using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public class ListCommandTests
{
    [Fact]
    public void NoConnectedMonitorsReturnsNoHardwareWithoutReadsOrWrites()
    {
        var hardware = new FakeHardware();
        var context = new CommandContext(
            new DdcMuxConfig(),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"),
            hardware);

        var exit = ListCommand.Run(
            new ParsedArgs("list", [], false, false, false),
            context);

        Assert.Equal(ExitCode.NoHardware, exit);
        Assert.Equal(1, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }
}
