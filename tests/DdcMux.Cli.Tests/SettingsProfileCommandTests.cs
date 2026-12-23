using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class SettingsProfileCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ddcmux-settings-profile-command-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ProfilesListsCaseInsensitiveNamesWithoutTouchingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = ProfileConfig();
        config.SettingsProfiles.Insert(0, Profile("z-Night", "1001", ("brightness", 20u)));

        var result = Run(Args("profiles"), hardware, config);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.True(
            result.Stdout.IndexOf("Desk", StringComparison.Ordinal) <
            result.Stdout.IndexOf("z-Night", StringComparison.Ordinal));
        Assert.Contains("1\t1", result.Stdout);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public void ProfilesReloadsAndListsUnderTheConfigLockOnly()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var observer = new LockObserver();
        var latest = ProfileConfig();
        var runtime = new SettingsCommandRuntime(
            () => throw new InvalidOperationException("Profiles must not take HardwareLock."),
            _ => observer.EnterConfig(),
            _ =>
            {
                observer.AssertConfigOnly();
                return latest;
            },
            (_, _) => throw new InvalidOperationException("Profiles must not save."));

        var result = Run(Args("profiles"), hardware, ProfileConfig(), runtime);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(["config"], observer.EnteredScopes);
        Assert.Contains("Desk", result.Stdout);
    }

    [Theory]
    [InlineData("profiles")]
    [InlineData("capture")]
    [InlineData("delete")]
    public void ReadOrConfigOnlyProfileCommandsRejectVerificationFlags(string operation)
    {
        var operands = operation switch
        {
            "profiles" => new[] { operation },
            "capture" => new[] { operation, "Desk", "TopLeft", "brightness" },
            _ => new[] { operation, "Desk" }
        };

        foreach (var verify in new[] { true, false })
        {
            var args = ArgsWith(
                verify: verify,
                noVerify: !verify,
                operands: operands);
            var result = RunWithoutContext(args);

            Assert.Equal((int)ExitCode.ConfigError, result.Exit);
            Assert.Contains("does not accept --verify or --no-verify", result.Stderr);
        }
    }

    [Theory]
    [InlineData(false, new[] { "capture", "Desk", "brightness" })]
    [InlineData(true, new[] { "capture", "Desk", "TopLeft", "brightness" })]
    [InlineData(false, new[] { "apply", "Desk" })]
    [InlineData(true, new[] { "apply", "Desk", "TopLeft" })]
    public void CaptureAndApplyRequireExactlyOneExplicitTarget(bool all, string[] operands)
    {
        var result = RunWithoutContext(ArgsWith(all: all, operands: operands));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Usage:", result.Stderr);
    }

    [Fact]
    public void CaptureRejectsDuplicateSettingNamesCaseInsensitivelyBeforeHardware()
    {
        var result = RunWithoutContext(Args(
            "capture", "Desk", "TopLeft", "brightness", "BRIGHTNESS"));

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("specified more than once", result.Stderr);
    }

    [Fact]
    public void ApplyUsesCaseInsensitiveProfileNameAndAllMeansOnlyProfileMembers()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var result = Run(
            ArgsWith(all: true, noVerify: true, operands: ["apply", "dEsK"]),
            hardware,
            ProfileConfig());

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        var write = Assert.Single(hardware.WriteLog);
        Assert.Equal(@"\\.\DISPLAY17", write.GdiName);
        Assert.Equal(VcpCode.Brightness, write.Code);
        Assert.Equal(40u, write.Value);
        Assert.Equal(string.Empty, result.Stderr);
    }

    [Fact]
    public void ApplyReloadsTheLatestProfileInsideHardwareWithoutTakingTheConfigLock()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var observer = new LockObserver();
        var initial = ProfileConfig();
        var latest = ProfileConfig();
        latest.SettingsProfiles[0].Monitors[0].Settings[0].Value = 25;
        var runtime = new SettingsCommandRuntime(
            observer.EnterHardware,
            _ => observer.EnterConfig(),
            _ => throw new InvalidOperationException("Apply must not take ConfigFileLock."),
            (_, _) => throw new InvalidOperationException("Apply must not save."),
            _ =>
            {
                observer.AssertHardwareOnly();
                return latest;
            });

        var result = Run(
            ArgsWith(noVerify: true, operands: ["apply", "Desk", "TopLeft"]),
            hardware,
            initial,
            runtime);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal(["hardware"], observer.EnteredScopes);
        Assert.Equal(25u, Assert.Single(hardware.WriteLog).Value);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("delete")]
    public void UnknownProfileNamesAreConfigurationErrors(string operation)
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var operands = operation == "apply"
            ? new[] { operation, "Missing", "TopLeft" }
            : new[] { operation, "Missing" };

        var result = Run(ArgsWith(noVerify: operation == "apply", operands: operands), hardware);

        Assert.Equal((int)ExitCode.ConfigError, result.Exit);
        Assert.Contains("Unknown settings profile 'Missing'", result.Stderr);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void SettingsProfilesRemainSeparateFromTheInputProfileNamespace()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = ProfileConfig();
        config.Sources.Add("Desk");
        config.Monitors[0].Inputs.Add(new InputMapping { Label = "Desk", Value = 18 });

        var settings = Run(
            ArgsWith(noVerify: true, operands: ["apply", "Desk", "TopLeft"]),
            hardware,
            config);

        Assert.Equal((int)ExitCode.Ok, settings.Exit);
        Assert.DoesNotContain(hardware.WriteLog, write => write.Code == VcpCode.InputSelect);
        Assert.Contains(hardware.WriteLog, write => write.Code == VcpCode.Brightness);
    }

    [Fact]
    public void CaptureNeverOverlapsHardwareAndConfigScopes()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var observer = new LockObserver();
        var initial = ProfileConfig();
        DdcMuxConfig? saved = null;
        var runtime = new SettingsCommandRuntime(
            observer.EnterHardware,
            _ => observer.EnterConfig(),
            _ =>
            {
                observer.AssertConfigOnly();
                return initial;
            },
            (config, _) =>
            {
                observer.AssertConfigOnly();
                saved = config;
            });

        var result = Run(
            Args("capture", "Reading", "TopLeft", "brightness"),
            hardware,
            initial,
            runtime);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.NotNull(saved);
        Assert.Contains(saved.SettingsProfiles, profile => profile.Name == "Reading");
        Assert.Equal(["hardware", "config"], observer.EnteredScopes);
    }

    [Fact]
    public void CaptureReloadsNewestConfigAfterHardwareAndPreservesDesiredSourceUpdate()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var initial = ProfileConfig();
        initial.Sources.AddRange(["Home", "Work"]);
        initial.DesiredSource = "Home";
        var latest = Clone(initial);
        DdcMuxConfig? saved = null;
        var runtime = SettingsCommandRuntime.ForTesting(
            loadFullWhileLocked: _ => latest,
            saveWhileLocked: (config, _) => saved = config,
            afterHardwarePhase: () => latest.DesiredSource = "Work");

        var result = Run(
            Args("capture", "Reading", "TopLeft", "brightness"),
            hardware,
            initial,
            runtime);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Equal("Work", saved?.DesiredSource);
        Assert.Contains(saved!.SettingsProfiles, profile => profile.Name == "Reading");
    }

    [Fact]
    public void FailedCaptureIsAtomicAndDoesNotCreateFailureLog()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var config = ProfileConfig();
        var original = Clone(config);
        var saved = false;
        var logPath = Path.Combine(_directory, "capture.log");
        var runtime = SettingsCommandRuntime.ForTesting(
            loadFullWhileLocked: _ => config,
            saveWhileLocked: (_, _) => saved = true);

        var result = Run(
            Args("capture", "Reading", "TopLeft", "brightness"),
            hardware,
            config,
            runtime,
            logPath);

        Assert.Equal((int)ExitCode.Partial, result.Exit);
        Assert.False(saved);
        Assert.Equal(original.DesiredSource, config.DesiredSource);
        Assert.Equal(original.SettingsProfiles.Count, config.SettingsProfiles.Count);
        Assert.False(File.Exists(logPath));
        Assert.Contains("not saved", result.Stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApplyMutationFailureIsLogged()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("1002").ReadsToFail = 1;
        var logPath = Path.Combine(_directory, "apply.log");

        var result = Run(
            ArgsWith(noVerify: true, operands: ["apply", "Desk", "TopLeft"]),
            hardware,
            ProfileConfig(),
            failureLogPath: logPath);

        Assert.Equal((int)ExitCode.Partial, result.Exit);
        Assert.Contains("FAILED settings apply Desk", File.ReadAllText(logPath));
    }

    [Fact]
    public void DeleteUsesCaseInsensitiveNameAndPersistsTheLatestConfig()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var latest = ProfileConfig();
        DdcMuxConfig? saved = null;
        var runtime = SettingsCommandRuntime.ForTesting(
            loadFullWhileLocked: _ => latest,
            saveWhileLocked: (config, _) => saved = config);

        var result = Run(Args("delete", "dEsK"), hardware, latest, runtime);

        Assert.Equal((int)ExitCode.Ok, result.Exit);
        Assert.Empty(saved!.SettingsProfiles);
        Assert.Contains("Deleted settings profile 'Desk'", result.Stdout);
        Assert.Equal(0, hardware.EnumerateCalls);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private Captured Run(
        ParsedArgs args,
        FakeHardware hardware,
        DdcMuxConfig? config = null,
        SettingsCommandRuntime? runtime = null,
        string? failureLogPath = null)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".json");
        var effectiveConfig = config ?? ProfileConfig();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SettingsCommand.Run(
            args,
            stdout,
            stderr,
            () => new CommandContext(effectiveConfig, path, hardware),
            failureLogPath,
            runtime ?? SettingsCommandRuntime.ForTesting(loadFullWhileLocked: _ => effectiveConfig));
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static Captured RunWithoutContext(ParsedArgs args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SettingsCommand.Run(
            args,
            stdout,
            stderr,
            () => throw new InvalidOperationException("Static validation must precede context creation."));
        return new Captured(exit, stdout.ToString(), stderr.ToString());
    }

    private static ParsedArgs Args(params string[] operands) => ArgsWith(operands: operands);

    private static ParsedArgs ArgsWith(
        bool all = false,
        bool noVerify = false,
        bool verify = false,
        params string[] operands) =>
        new("settings", operands, noVerify, Json: false, Help: false, verify, all);

    private static DdcMuxConfig ProfileConfig() => new()
    {
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "TopLeft", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268
            },
            new MonitorConfig
            {
                Alias = "TopRight", EdidSerial = "1001", Model = "Q27G2G4", Uid = 264
            }
        },
        SettingsProfiles =
        {
            Profile("Desk", "1002", ("brightness", 40u))
        }
    };

    private static SettingsProfileConfig Profile(
        string name,
        string serial,
        params (string Name, uint Value)[] settings) => new()
    {
        Name = name,
        Monitors =
        {
            new MonitorSettingsConfig
            {
                EdidSerial = serial,
                Settings = settings.Select(setting => new SettingValueConfig
                {
                    Name = setting.Name,
                    Value = setting.Value
                }).ToList()
            }
        }
    };

    private static DdcMuxConfig Clone(DdcMuxConfig config) => new()
    {
        SchemaVersion = config.SchemaVersion,
        Sources = [.. config.Sources],
        DesiredSource = config.DesiredSource,
        Monitors =
        [
            .. config.Monitors.Select(monitor => new MonitorConfig
            {
                Alias = monitor.Alias,
                EdidSerial = monitor.EdidSerial,
                Model = monitor.Model,
                Uid = monitor.Uid,
                Inputs = [.. monitor.Inputs.Select(input => new InputMapping
                {
                    Label = input.Label,
                    Value = input.Value
                })]
            })
        ],
        SettingsProfiles =
        [
            .. config.SettingsProfiles.Select(profile => Profile(
                profile.Name,
                profile.Monitors[0].EdidSerial,
                [.. profile.Monitors[0].Settings.Select(setting => (setting.Name, setting.Value))]))
        ]
    };

    private sealed record Captured(int Exit, string Stdout, string Stderr);

    private sealed class LockObserver
    {
        private bool _hardware;
        private bool _config;

        public List<string> EnteredScopes { get; } = [];

        public IDisposable EnterHardware()
        {
            if (_config) throw new InvalidOperationException("Hardware and config locks overlapped.");
            _hardware = true;
            EnteredScopes.Add("hardware");
            return new Scope(() => _hardware = false);
        }

        public IDisposable EnterConfig()
        {
            if (_hardware) throw new InvalidOperationException("Hardware and config locks overlapped.");
            _config = true;
            EnteredScopes.Add("config");
            return new Scope(() => _config = false);
        }

        public void AssertConfigOnly()
        {
            Assert.True(_config);
            Assert.False(_hardware);
        }

        public void AssertHardwareOnly()
        {
            Assert.True(_hardware);
            Assert.False(_config);
        }

        private sealed class Scope(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
