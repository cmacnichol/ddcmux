namespace DdcMux.Cli.Tests;

public sealed class FirstRunTests
{
    [Theory]
    [InlineData("list")]
    [InlineData("doctor")]
    [InlineData("get")]
    [InlineData("set")]
    [InlineData("help")]
    public void HardwareDiagnosticCommandsDoNotRequireAProfile(string command)
    {
        Assert.False(FirstRun.RequiresProfile(command));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void ExplicitHelpFormsStillSetTheHelpFlag(string argument)
    {
        Assert.True(ArgParser.Parse([argument]).Help);
    }
}
