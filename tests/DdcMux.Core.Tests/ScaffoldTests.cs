namespace DdcMux.Core.Tests;

public class ScaffoldTests
{
    [Fact]
    public void CoreAssemblyIsReferencable()
    {
        var asm = typeof(DdcMux.Core.VcpCode).Assembly;
        Assert.Equal("DdcMux.Core", asm.GetName().Name);
    }
}
