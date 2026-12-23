namespace DdcMux.Core.Tests;

public sealed class SettingsSnapshotValidatorTests
{
    [Fact]
    public void AcceptsACompleteSnapshotAndPermitsDiagnosticDrift()
    {
        var snapshot = ValidSnapshot();
        snapshot.Monitors[0].Alias = "Renamed display";
        snapshot.Monitors[0].Model = "Different model";
        snapshot.Monitors[0].Settings[0].Maximum = 255;

        SettingsSnapshotValidator.Validate(snapshot);
    }

    [Fact]
    public void RejectsAnUnsupportedSchemaVersion()
    {
        AssertInvalid(
            "Unsupported settings snapshot schema version '2'.",
            snapshot => snapshot.SchemaVersion = 2);
    }

    [Fact]
    public void RejectsAnOmittedExportTimestamp()
    {
        AssertInvalid(
            "Settings snapshot export timestamp must be present.",
            snapshot => snapshot.ExportedAtUtc = default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyMonitorSerials(string serial)
    {
        AssertInvalid(
            "Settings snapshot monitor at index 0 must have a non-empty EDID serial.",
            snapshot => snapshot.Monitors[0].EdidSerial = serial);
    }

    [Fact]
    public void RejectsDuplicateMonitorSerialsCaseInsensitively()
    {
        AssertInvalid(
            "Settings snapshot contains duplicate monitor serial 'SERIAL-A'.",
            snapshot => snapshot.Monitors.Add(new SnapshotMonitor
            {
                EdidSerial = "SERIAL-A",
                Settings = { new SnapshotSetting { Name = "contrast", Vcp = "12" } }
            }));
    }

    [Fact]
    public void RejectsDuplicateSettingsCaseInsensitively()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' contains duplicate setting 'BRIGHTNESS'.",
            snapshot => snapshot.Monitors[0].Settings.Add(
                new SnapshotSetting { Name = "BRIGHTNESS", Vcp = "10" }));
    }

    [Fact]
    public void RejectsUnknownSettingNames()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' contains unknown setting 'overdrive'.",
            snapshot => snapshot.Monitors[0].Settings[0].Name = "overdrive");
    }

    [Fact]
    public void RejectsUnknownVcpCodes()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' setting 'brightness' contains unknown VCP code 'FF'.",
            snapshot => snapshot.Monitors[0].Settings[0].Vcp = "FF");
    }

    [Fact]
    public void RejectsMismatchedSettingNamesAndVcpCodes()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' setting name 'brightness' does not match VCP code '12' ('contrast').",
            snapshot => snapshot.Monitors[0].Settings[0].Vcp = "12");
    }

    [Fact]
    public void RejectsPowerEntries()
    {
        AssertInvalid(
            "Settings snapshots must not contain the power setting.",
            snapshot => snapshot.Monitors[0].Settings[0] = new SnapshotSetting
            {
                Name = "power",
                Vcp = "D6",
                ImportPolicy = SnapshotImportPolicy.Never
            });
    }

    [Fact]
    public void RejectsUndefinedImportPolicies()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' setting 'brightness' has invalid import policy '99'.",
            snapshot => snapshot.Monitors[0].Settings[0].ImportPolicy = (SnapshotImportPolicy)99);
    }

    [Fact]
    public void RejectsImportPoliciesThatDisagreeWithTheCatalog()
    {
        AssertInvalid(
            "Settings snapshot monitor 'serial-a' setting 'brightness' import policy 'ExplicitInputOptIn' does not match catalog policy 'Default'.",
            snapshot => snapshot.Monitors[0].Settings[0].ImportPolicy = SnapshotImportPolicy.ExplicitInputOptIn);
    }

    [Theory]
    [InlineData(PartialDocument.Monitors)]
    [InlineData(PartialDocument.Monitor)]
    [InlineData(PartialDocument.Settings)]
    [InlineData(PartialDocument.Setting)]
    public void RejectsPartialDocuments(PartialDocument partialDocument)
    {
        var snapshot = ValidSnapshot();
        switch (partialDocument)
        {
            case PartialDocument.Monitors:
                snapshot.Monitors = null!;
                break;
            case PartialDocument.Monitor:
                snapshot.Monitors[0] = null!;
                break;
            case PartialDocument.Settings:
                snapshot.Monitors[0].Settings = null!;
                break;
            case PartialDocument.Setting:
                snapshot.Monitors[0].Settings[0] = null!;
                break;
        }

        var exception = Assert.Throws<ConfigException>(
            () => SettingsSnapshotValidator.Validate(snapshot));

        Assert.Contains("must not be null", exception.Message, StringComparison.Ordinal);
    }

    private static void AssertInvalid(string expectedMessage, Action<SettingsSnapshot> mutate)
    {
        var snapshot = ValidSnapshot();
        mutate(snapshot);

        var exception = Assert.Throws<ConfigException>(
            () => SettingsSnapshotValidator.Validate(snapshot));

        Assert.Equal(expectedMessage, exception.Message);
    }

    private static SettingsSnapshot ValidSnapshot() => new()
    {
        SchemaVersion = 1,
        ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"),
        Monitors =
        {
            new SnapshotMonitor
            {
                Alias = "Left",
                EdidSerial = "serial-a",
                Model = "Example",
                Settings =
                {
                    new SnapshotSetting
                    {
                        Name = "brightness",
                        Vcp = "10",
                        Value = 42,
                        Maximum = 100,
                        ImportPolicy = SnapshotImportPolicy.Default
                    }
                }
            }
        }
    };

    public enum PartialDocument { Monitors, Monitor, Settings, Setting }
}
