namespace DdcMux.Core.Tests;

public class VcpOperationTypesTests
{
    [Theory]
    [InlineData(VcpOperationOutcome.AlreadyCorrect, false)]
    [InlineData(VcpOperationOutcome.Applied, false)]
    [InlineData(VcpOperationOutcome.Recovered, false)]
    [InlineData(VcpOperationOutcome.AcknowledgedUnverifiable, false)]
    [InlineData(VcpOperationOutcome.Failed, true)]
    [InlineData(VcpOperationOutcome.Absent, true)]
    [InlineData(VcpOperationOutcome.Unreadable, true)]
    [InlineData(VcpOperationOutcome.Unsupported, true)]
    [InlineData(VcpOperationOutcome.OutOfRange, true)]
    [InlineData(VcpOperationOutcome.Collision, true)]
    [InlineData(VcpOperationOutcome.Excluded, false)]
    public void AnyFailedClassifiesEachOutcome(VcpOperationOutcome outcome, bool expected)
    {
        var report = new VcpOperationReport("brightness", [
            new VcpOperationResult(
                "desk", "serial", "Brightness", VcpCode.Brightness,
                20, 50, 100, outcome, null)
        ]);

        Assert.Equal(expected, report.AnyFailed);
    }
}
