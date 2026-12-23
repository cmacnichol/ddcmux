using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class SettingsSnapshotServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddcmux-snapshot-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExportBatchReadsTheSnapshotCatalogAndKeepsUnreadableRowsInInspectionOnly()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var desk = Selected(hardware.PanelBySerial("1002"), "Desk");

        var export = new SettingsSnapshotService().Export(
            [desk], hardware, DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"));

        var inspection = Assert.Single(export.Inspection);
        Assert.Equal(
            VcpSettingCatalog.All
                .Where(setting => setting.AllowedOperations.Contains(ManagedVcpOperation.Snapshot))
                .Select(setting => setting.Code),
            Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Contains(inspection.Settings, setting => setting.Name == "contrast" && !setting.Readable);
        Assert.Equal(
            inspection.Settings.Where(setting => setting.Readable).Select(setting => setting.Name),
            Assert.Single(export.Snapshot.Monitors).Settings.Select(setting => setting.Name));
        Assert.Equal(2, export.Snapshot.Monitors.Single().Settings.Count);
    }

    [Fact]
    public void ExportIncludesInputWithExplicitOptInAndExcludesPower()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var export = new SettingsSnapshotService().Export(
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"));

        var monitor = Assert.Single(export.Snapshot.Monitors);
        var input = Assert.Single(monitor.Settings, setting => setting.Name == "input-select");
        Assert.Equal("60", input.Vcp);
        Assert.Equal(SnapshotImportPolicy.ExplicitInputOptIn, input.ImportPolicy);
        Assert.DoesNotContain(monitor.Settings, setting => setting.Name == "power");
        Assert.Single(export.Snapshot.Monitors);
        Assert.Equal(2, export.Snapshot.Monitors.Sum(item => item.Settings.Count));
    }

    [Fact]
    public void ExportRejectsAnOmittedTimestampBeforeReturningASnapshot()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var exception = Assert.Throws<ConfigException>(() => new SettingsSnapshotService().Export(
            [Selected(hardware.PanelBySerial("1002"), "Desk")], hardware, default));

        Assert.Equal("Settings snapshot export timestamp must be present.", exception.Message);
    }

    [Fact]
    public void ExportRejectsAnAllUnreadableTargetInsteadOfReturningAnUnsaveableSnapshot()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = int.MaxValue;

        var exception = Assert.Throws<ConfigException>(() => new SettingsSnapshotService().Export(
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            DateTimeOffset.Parse("2026-07-31T12:34:56+00:00")));

        Assert.Equal("Settings snapshot must contain at least one monitor.", exception.Message);
    }

    [Fact]
    public void SaveAtomicallyReplacesACompleteExistingSnapshotAndLoadValidatesIt()
    {
        var path = Path.Combine(_directory, "nested", "snapshot.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "old incomplete contents");
        var snapshot = Snapshot(value: 42);

        SettingsSnapshotService.SaveAtomically(snapshot, path);
        var loaded = SettingsSnapshotService.Load(path);

        Assert.Equal(42u, Assert.Single(Assert.Single(loaded.Monitors).Settings).Value);
        Assert.DoesNotContain("old incomplete contents", File.ReadAllText(path));
    }

    [Fact]
    public void SaveAtomicallyCreatesMissingParents()
    {
        var path = Path.Combine(_directory, "missing", "parents", "snapshot.json");

        SettingsSnapshotService.SaveAtomically(Snapshot(value: 17), path);

        Assert.True(File.Exists(path));
        Assert.Equal(17u, Assert.Single(Assert.Single(SettingsSnapshotService.Load(path).Monitors).Settings).Value);
    }

    [Fact]
    public void SaveAtomicallyCleansItsTemporaryFileWhenPublicationFails()
    {
        var path = Path.Combine(_directory, "snapshot.json");
        Directory.CreateDirectory(path);

        Assert.Throws<ConfigException>(() => SettingsSnapshotService.SaveAtomically(Snapshot(value: 17), path));

        Assert.Empty(Directory.GetFiles(_directory, ".snapshot.json.*.tmp"));
    }

    [Fact]
    public void SaveAtomicallyRefusesDirectoryTargets()
    {
        var path = Path.Combine(_directory, "snapshot.json");
        Directory.CreateDirectory(path);

        var exception = Assert.Throws<ConfigException>(() => SettingsSnapshotService.SaveAtomically(Snapshot(value: 17), path));

        Assert.Contains("Could not write", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DiffMatchesOnlySerialAndIgnoresDiagnosticAliasAndModelDrift()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 90);
        snapshot.Monitors[0].Alias = "Old desk name";
        snapshot.Monitors[0].Model = "Old model";

        var results = new SettingsSnapshotService().Diff(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware);

        var result = Assert.Single(results);
        Assert.Equal("Desk", result.Alias);
        Assert.Equal("1002", result.EdidSerial);
        Assert.Equal("brightness", result.Setting);
        Assert.Equal(VcpCode.Brightness, result.Code);
        Assert.Equal(90u, result.Current);
        Assert.Equal(90u, result.Target);
        Assert.Equal(100u, result.Maximum);
        Assert.False(result.Changed);
        Assert.Equal(VcpOperationOutcome.AlreadyCorrect, result.Outcome);
        Assert.Null(result.Detail);
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Equal([VcpCode.Brightness], Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void DiffReportsMissingSnapshotSerialAndContinuesOtherPresentTargets()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = new SettingsSnapshot
        {
            ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"),
            Monitors =
            [
                SnapshotMonitor("1002", value: 90),
                SnapshotMonitor("MISSING", value: 20)
            ]
        };

        var results = new SettingsSnapshotService().Diff(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware);

        Assert.Collection(
            results,
            result =>
            {
                Assert.Equal("1002", result.EdidSerial);
                Assert.Equal(VcpOperationOutcome.AlreadyCorrect, result.Outcome);
            },
            result =>
            {
                Assert.Equal("MISSING", result.EdidSerial);
                Assert.Equal(VcpOperationOutcome.Absent, result.Outcome);
                Assert.False(result.Changed);
                Assert.NotNull(result.Detail);
            });
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void DiffReportsChangedUnreadableAndOutOfRangeSettingsWithoutWriting()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var desk = hardware.PanelBySerial("1002");
        var right = hardware.PanelBySerial("1001");
        desk.ReadsToFail = 1;
        var snapshot = new SettingsSnapshot
        {
            ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"),
            Monitors =
            [
                SnapshotMonitor("1002", value: 40),
                SnapshotMonitor("1001", value: 101)
            ]
        };

        var results = new SettingsSnapshotService().Diff(
            snapshot,
            [Selected(desk, "Desk"), Selected(right, "Right")],
            hardware);

        Assert.Collection(
            results,
            result =>
            {
                Assert.Equal("1002", result.EdidSerial);
                Assert.Equal(VcpOperationOutcome.Unreadable, result.Outcome);
                Assert.Null(result.Current);
                Assert.Null(result.Maximum);
                Assert.False(result.Changed);
            },
            result =>
            {
                Assert.Equal("1001", result.EdidSerial);
                Assert.Equal(VcpOperationOutcome.OutOfRange, result.Outcome);
                Assert.Equal(90u, result.Current);
                Assert.Equal(100u, result.Maximum);
                Assert.Equal(101u, result.Target);
                Assert.False(result.Changed);
            });
        Assert.Equal(2, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void DiffUsesOneOrderedBatchPerPresentTargetAndComparesInputSelect()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 40);
        snapshot.Monitors[0].Settings.Add(new SnapshotSetting
        {
            Name = "input-select",
            Vcp = "60",
            Value = 15,
            Maximum = 100,
            ImportPolicy = SnapshotImportPolicy.ExplicitInputOptIn
        });

        var results = new SettingsSnapshotService().Diff(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware);

        Assert.Collection(
            results,
            result =>
            {
                Assert.Equal("brightness", result.Setting);
                Assert.True(result.Changed);
                Assert.Equal(VcpOperationOutcome.Applied, result.Outcome);
                Assert.Equal(90u, result.Current);
                Assert.Equal(40u, result.Target);
            },
            result =>
            {
                Assert.Equal("input-select", result.Setting);
                Assert.True(result.Changed);
                Assert.Equal(VcpOperationOutcome.Applied, result.Outcome);
                Assert.Equal(17u, result.Current);
                Assert.Equal(15u, result.Target);
            });
        var batch = Assert.Single(hardware.ReadManyLog);
        Assert.Equal([VcpCode.Brightness, VcpCode.InputSelect], batch.Codes);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportValidatesTheEntireDocumentBeforeItReadsOrWritesHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 40);
        snapshot.Monitors.Add(SnapshotMonitor("1001", value: 20));
        snapshot.Monitors[1].Settings.Add(new SnapshotSetting
        {
            Name = "BRIGHTNESS",
            Vcp = "10",
            Value = 20,
            Maximum = 100,
            ImportPolicy = SnapshotImportPolicy.Default
        });

        var exception = Assert.Throws<ConfigException>(() => new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            includeInput: false));

        Assert.Contains("duplicate setting", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportRequiresTheSelectedSerialScopeToExactlyMatchTheSnapshot()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 40);
        snapshot.Monitors.Add(SnapshotMonitor("1001", value: 20));

        var exception = Assert.Throws<ConfigException>(() => new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            includeInput: false));

        Assert.Equal("Selected monitors do not exactly match the settings snapshot serial scope.", exception.Message);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportRejectsDuplicateSelectedSerialsBeforeHardwareReads()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var panel = hardware.PanelBySerial("1002");

        var exception = Assert.Throws<ConfigException>(() => new SettingsSnapshotService().PlanImport(
            Snapshot(value: 40),
            [Selected(panel, "Desk"), Selected(panel, "Duplicate")],
            hardware,
            includeInput: false));

        Assert.Equal(
            "Selected monitors must have unique non-empty EDID serials for settings snapshot import.",
            exception.Message);
        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportExcludesInputByDefaultWithoutReadingOrPlanningIt()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 40);
        snapshot.Monitors[0].Settings.Add(InputSetting(value: 15));

        var plan = new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            includeInput: false);

        Assert.Equal("settings import", plan.Operation);
        var excluded = Assert.Single(plan.PreflightResults);
        Assert.Equal("input-select", excluded.Setting);
        Assert.Equal(VcpOperationOutcome.Excluded, excluded.Outcome);
        Assert.False(new VcpOperationReport(plan.Operation, plan.PreflightResults).AnyFailed);
        var write = Assert.Single(plan.Writes);
        Assert.Equal("brightness", write.Setting);
        Assert.Equal([VcpCode.Brightness], Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportIncludesInputOnlyWithExplicitOptInAndCarriesManagedSettleMetadata()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 40);
        snapshot.Monitors[0].Settings = [InputSetting(value: 15)];

        var plan = new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            includeInput: true);

        var write = Assert.Single(plan.Writes);
        Assert.Equal("input-select", write.Setting);
        Assert.Equal(VcpCode.InputSelect, write.Code);
        Assert.Equal(VerificationPolicy.Managed, write.Verification);
        Assert.NotNull(write.StaticSettle);
        Assert.Equal(SettleProfile.For(VcpCode.InputSelect), write.StaticSettle);
        Assert.Empty(plan.PreflightResults);
        Assert.Equal([VcpCode.InputSelect], Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportReportsDisabledWritesAndOutOfRangeValuesWithoutPlanningThem()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var snapshot = Snapshot(value: 101);
        snapshot.Monitors[0].Settings.Add(new SnapshotSetting
        {
            Name = "contrast",
            Vcp = "12",
            Value = 20,
            Maximum = 100,
            ImportPolicy = SnapshotImportPolicy.Default
        });

        var plan = new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk")],
            hardware,
            includeInput: false);

        Assert.Empty(plan.Writes);
        Assert.Contains(plan.PreflightResults, result => result.Outcome == VcpOperationOutcome.OutOfRange);
        Assert.Contains(plan.PreflightResults, result => result.Outcome == VcpOperationOutcome.Unsupported);
        Assert.Equal([VcpCode.Brightness], Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void PlanImportContinuesPlanningTheValidTargetWhenAnotherTargetIsUnreadable()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var snapshot = new SettingsSnapshot
        {
            ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"),
            Monitors = [SnapshotMonitor("1002", 40), SnapshotMonitor("1001", 20)]
        };

        var plan = new SettingsSnapshotService().PlanImport(
            snapshot,
            [Selected(hardware.PanelBySerial("1002"), "Desk"), Selected(hardware.PanelBySerial("1001"), "Right")],
            hardware,
            includeInput: false);

        var unreadable = Assert.Single(plan.PreflightResults);
        Assert.Equal("1002", unreadable.EdidSerial);
        Assert.Equal(VcpOperationOutcome.Unreadable, unreadable.Outcome);
        var write = Assert.Single(plan.Writes);
        Assert.Equal("1001", write.Identity.EdidSerial);
        Assert.Equal(20u, write.Target);
        Assert.Equal(2, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private static SelectedMonitor Selected(FakeHardware.Panel panel, string alias) =>
        new(alias, panel.Identity, panel.GdiName, panel.Identity.Model, Present: true);

    private static SettingsSnapshot Snapshot(uint value) => new()
    {
        ExportedAtUtc = DateTimeOffset.Parse("2026-07-31T12:34:56+00:00"),
        Monitors =
        [
            SnapshotMonitor("1002", value)
        ]
    };

    private static SnapshotMonitor SnapshotMonitor(string serial, uint value) => new()
    {
        Alias = $"Snapshot {serial}",
        EdidSerial = serial,
        Model = "Snapshot model",
        Settings =
        [
            new SnapshotSetting
            {
                Name = "brightness",
                Vcp = "10",
                Value = value,
                Maximum = 100,
                ImportPolicy = SnapshotImportPolicy.Default
            }
        ]
    };

    private static SnapshotSetting InputSetting(uint value) => new()
    {
        Name = "input-select",
        Vcp = "60",
        Value = value,
        Maximum = 100,
        ImportPolicy = SnapshotImportPolicy.ExplicitInputOptIn
    };
}
