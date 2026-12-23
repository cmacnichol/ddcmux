using System.Text.Json;

namespace DdcMux.Core.Tests;

public sealed class SettingsSnapshotSerializationTests
{
    [Fact]
    public void RoundTripsTheVersionOneGoldenDocumentThroughTheDedicatedContext()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "settings-snapshot-v1.json");
        var expected = File.ReadAllText(fixturePath).Replace("\r\n", "\n").TrimEnd('\n');

        var snapshot = JsonSerializer.Deserialize(
            expected,
            SettingsSnapshotJsonContext.Default.SettingsSnapshot);

        var actual = JsonSerializer.Serialize(
            snapshot,
            SettingsSnapshotJsonContext.Default.SettingsSnapshot).Replace("\r\n", "\n");

        Assert.NotNull(snapshot);
        Assert.Equal(expected, actual);
        Assert.Equal(1, snapshot.SchemaVersion);
        Assert.Equal(DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"), snapshot.ExportedAtUtc);
        Assert.Equal("10", snapshot.Monitors[0].Settings[0].Vcp);
        Assert.Equal("1A", snapshot.Monitors[0].Settings[1].Vcp);
        Assert.Equal(SnapshotImportPolicy.Default, snapshot.Monitors[0].Settings[0].ImportPolicy);
        Assert.Equal(SnapshotImportPolicy.ExplicitInputOptIn, snapshot.Monitors[0].Settings[2].ImportPolicy);
    }
}
