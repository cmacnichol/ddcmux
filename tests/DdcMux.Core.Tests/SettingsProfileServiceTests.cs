using DdcMux.TestSupport;

namespace DdcMux.Core.Tests;

public sealed class SettingsProfileServiceTests
{
    [Fact]
    public void ListValidatesAndOrdersProfilesCaseInsensitively()
    {
        var config = Config();
        config.SettingsProfiles =
        [
            Profile("zulu", ("SERIAL-A", 10u)),
            Profile("Alpha", ("SERIAL-A", 20u)),
            Profile("bravo", ("SERIAL-A", 30u))
        ];

        var profiles = new SettingsProfileService().List(config);

        Assert.Equal(["Alpha", "bravo", "zulu"], profiles.Select(profile => profile.Name));
    }

    [Fact]
    public void CaptureReadsOneOrderedBatchPerPresentMonitorAndReportsEveryPair()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var desk = Selected(hardware.PanelBySerial("1002"), "Desk");
        var offline = new SelectedMonitor(
            "Offline",
            new MonitorIdentity("OFFLINE", "Saved", 9),
            GdiName: null,
            "Saved",
            Present: false);
        var brightness = VcpSettingCatalog.Require("brightness");

        var capture = new SettingsProfileService().Capture(
            hardware, [desk, offline], [brightness], "Evening");

        Assert.Equal("Evening", capture.Profile);
        Assert.False(capture.Complete);
        Assert.Equal(2, capture.Results.Count);
        Assert.Collection(capture.Results,
            result =>
            {
                Assert.Equal(("Desk", "1002", "brightness", VcpCode.Brightness),
                    (result.Alias, result.EdidSerial, result.Setting, result.Code));
                Assert.True(result.Readable);
                Assert.Equal(90u, result.Value);
                Assert.Equal(100u, result.Maximum);
                Assert.Null(result.Detail);
            },
            result =>
            {
                Assert.Equal("Offline", result.Alias);
                Assert.False(result.Readable);
                Assert.Null(result.Value);
                Assert.Null(result.Maximum);
                Assert.Equal("Monitor is not connected or is powered off.", result.Detail);
            });
        Assert.Equal(1, hardware.ReadManyCalls);
        Assert.Equal([VcpCode.Brightness], Assert.Single(hardware.ReadManyLog).Codes);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void MergeCaptureCreatesProfileOnNewestConfigWithoutOverwritingConcurrentFields()
    {
        var latest = Config();
        latest.DesiredSource = "Concurrent source";
        latest.SettingsProfiles.Add(Profile("Unrelated", ("SERIAL-B", 71u)));
        var capture = CompleteCapture("Evening", ("Desk", "SERIAL-A", 42u));

        var merged = new SettingsProfileService().MergeCapture(latest, capture);

        Assert.Equal("Concurrent source", merged.DesiredSource);
        Assert.Equal(["Unrelated", "Evening"], merged.SettingsProfiles.Select(profile => profile.Name));
        Assert.Equal(42u, merged.SettingsProfiles[1].Monitors[0].Settings[0].Value);
        Assert.Single(latest.SettingsProfiles);
    }

    [Fact]
    public void PlanApplyAllTargetsOnlyProfileMembersAndLetsValidTargetsProceed()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = HardwareConfig();
        config.SettingsProfiles.Add(Profile(
            "Evening",
            ("1002", 42u),
            ("1001", 142u)));

        var plan = new SettingsProfileService().PlanApply(
            config, "evening", monitorAlias: null, all: true, hardware);

        Assert.Equal("settings apply Evening", plan.Operation);
        var write = Assert.Single(plan.Writes);
        Assert.Equal(("Desk", "1002", "brightness", 42u, 90u),
            (write.Alias, write.Identity.EdidSerial, write.Setting, write.Target, write.CurrentValue));
        Assert.Equal(VerificationPolicy.Managed, write.Verification);
        var rejected = Assert.Single(plan.PreflightResults);
        Assert.Equal(("Studio", "1001", VcpOperationOutcome.OutOfRange, 90u, 142u, 100u),
            (rejected.Alias, rejected.EdidSerial, rejected.Outcome,
             rejected.Before, rejected.Target, rejected.Maximum));
        Assert.Equal(1, hardware.EnumerateCalls);
        Assert.Equal(2, hardware.ReadManyCalls);
        Assert.DoesNotContain(hardware.ReadManyLog,
            call => call.Monitor.GdiName == hardware.PanelBySerial("DEMO000001").GdiName);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void DeleteRemovesTheCaseInsensitiveProfileMatch()
    {
        var config = Config();
        config.SettingsProfiles =
        [
            Profile("Morning", ("SERIAL-A", 80u)),
            Profile("Evening", ("SERIAL-B", 20u))
        ];

        var deleted = new SettingsProfileService().Delete(config, "eVeNiNg");

        Assert.True(deleted);
        Assert.Equal(["Morning"], config.SettingsProfiles.Select(profile => profile.Name));
    }

    [Fact]
    public void CaptureRejectsDisabledOrForgedSettingsBeforeReadingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var monitor = Selected(hardware.PanelBySerial("1002"), "Desk");
        var service = new SettingsProfileService();

        Assert.Throws<ConfigException>(() => service.Capture(
            hardware,
            [monitor],
            [VcpSettingCatalog.Require("contrast")],
            "Evening"));
        Assert.Throws<ConfigException>(() => service.Capture(
            hardware,
            [monitor],
            [VcpSettingCatalog.Require("brightness") with { Code = 0x12 }],
            "Evening"));

        Assert.Equal(0, hardware.ReadManyCalls);
        Assert.Equal(0, hardware.ReadCalls);
    }

    [Fact]
    public void MergeCaptureSelectivelyReplacesValuesAndPreservesUnrelatedEntries()
    {
        var latest = Config();
        latest.SettingsProfiles =
        [
            Profile("Evening", ("SERIAL-A", 10u), ("SERIAL-B", 20u)),
            Profile("Unrelated", ("SERIAL-A", 70u))
        ];

        var merged = new SettingsProfileService().MergeCapture(
            latest,
            CompleteCapture("evening", ("Desk", "serial-a", 55u)));

        var evening = Assert.Single(merged.SettingsProfiles, profile => profile.Name == "Evening");
        Assert.Equal(55u, Assert.Single(evening.Monitors,
            monitor => monitor.EdidSerial == "SERIAL-A").Settings[0].Value);
        Assert.Equal(20u, Assert.Single(evening.Monitors,
            monitor => monitor.EdidSerial == "SERIAL-B").Settings[0].Value);
        Assert.Equal(70u, Assert.Single(merged.SettingsProfiles,
            profile => profile.Name == "Unrelated").Monitors[0].Settings[0].Value);
        Assert.Equal(10u, latest.SettingsProfiles[0].Monitors[0].Settings[0].Value);
    }

    [Fact]
    public void MergeCaptureRefusesIncompleteCaptureWithoutMutatingLatest()
    {
        var latest = Config();
        latest.SettingsProfiles.Add(Profile("Evening", ("SERIAL-A", 10u)));
        var incomplete = new SettingsCapture("Evening",
        [
            new CapturedSetting(
                "Desk", "SERIAL-A", "brightness", VcpCode.Brightness,
                Readable: false, Value: null, Maximum: null, "unreadable")
        ]);

        Assert.Throws<ConfigException>(() =>
            new SettingsProfileService().MergeCapture(latest, incomplete));

        Assert.Equal(10u, latest.SettingsProfiles[0].Monitors[0].Settings[0].Value);
    }

    [Fact]
    public void MergeCaptureRejectsSerialRemovedFromNewestConfig()
    {
        var latest = Config();
        var capture = CompleteCapture("Evening", ("Desk", "REMOVED", 42u));

        var exception = Assert.Throws<ConfigException>(() =>
            new SettingsProfileService().MergeCapture(latest, capture));

        Assert.Equal("Captured monitor serial 'REMOVED' is no longer configured.", exception.Message);
        Assert.Empty(latest.SettingsProfiles);
    }

    [Fact]
    public void PlanApplyNamedMonitorRequiresProfileMembershipBeforeHardwareAccess()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = HardwareConfig();
        config.SettingsProfiles.Add(Profile("Evening", ("1002", 42u)));

        var exception = Assert.Throws<ConfigException>(() =>
            new SettingsProfileService().PlanApply(
                config, "Evening", "Studio", all: false, hardware));

        Assert.Equal(
            "Settings profile 'Evening' has no entry for monitor alias 'Studio'.",
            exception.Message);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadManyCalls);
    }

    [Fact]
    public void UnknownApplyAndDeleteAreConfigurationErrorsWithoutHardwareOrMutation()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = HardwareConfig();

        Assert.Throws<ConfigException>(() => new SettingsProfileService().PlanApply(
            config, "Missing", monitorAlias: null, all: true, hardware));
        Assert.Throws<ConfigException>(() =>
            new SettingsProfileService().Delete(config, "Missing"));

        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Empty(config.SettingsProfiles);
    }

    [Fact]
    public void PublicOperationsFailClosedOnInvalidFullConfiguration()
    {
        var config = Config();
        config.SettingsProfiles.Add(Profile("Invalid", ("MISSING", 20u)));
        var service = new SettingsProfileService();

        Assert.Throws<ConfigException>(() => service.List(config));
        Assert.Throws<ConfigException>(() => service.Delete(config, "Invalid"));
        Assert.Throws<ConfigException>(() => service.PlanApply(
            config, "Invalid", monitorAlias: null, all: true, FakeHardware.ThreeMonitorRig()));
    }

    private static DdcMuxConfig Config() => new()
    {
        Monitors =
        [
            new MonitorConfig { Alias = "Desk", EdidSerial = "SERIAL-A", Model = "Panel A" },
            new MonitorConfig { Alias = "Studio", EdidSerial = "SERIAL-B", Model = "Panel B" }
        ]
    };

    private static DdcMuxConfig HardwareConfig() => new()
    {
        Monitors =
        [
            new MonitorConfig { Alias = "Desk", EdidSerial = "1002", Model = "Q27G2G4" },
            new MonitorConfig { Alias = "Studio", EdidSerial = "1001", Model = "Q27G2G4" },
            new MonitorConfig { Alias = "Wide", EdidSerial = "DEMO000001", Model = "Odyssey G95NC" }
        ]
    };

    private static SettingsProfileConfig Profile(
        string name,
        params (string Serial, uint Brightness)[] monitors) => new()
        {
            Name = name,
            Monitors =
            [
                .. monitors.Select(monitor => new MonitorSettingsConfig
                {
                    EdidSerial = monitor.Serial,
                    Settings =
                    [
                        new SettingValueConfig
                        {
                            Name = "brightness",
                            Value = monitor.Brightness
                        }
                    ]
                })
            ]
        };

    private static SelectedMonitor Selected(FakeHardware.Panel panel, string alias) =>
        new(alias, panel.Identity, panel.GdiName, panel.Identity.Model, Present: true);

    private static SettingsCapture CompleteCapture(
        string profile,
        params (string Alias, string Serial, uint Brightness)[] values) =>
        new(profile,
        [
            .. values.Select(value => new CapturedSetting(
                value.Alias,
                value.Serial,
                "brightness",
                VcpCode.Brightness,
                Readable: true,
                value.Brightness,
                Maximum: 100,
                Detail: null))
        ]);
}
