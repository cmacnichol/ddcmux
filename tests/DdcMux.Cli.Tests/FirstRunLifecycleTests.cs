using System.Text.Json;
using DdcMux.Cli.Setup;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;
using Spectre.Console;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class FirstRunLifecycleTests : IDisposable
{
    private const string LegacyWithoutSources = """
        {
          "SchemaVersion": 2,
          "Profiles": {},
          "Monitors": {
            "TopLeft": {
              "EdidSerial": "1002",
              "Model": "Q27G2G4",
              "Uid": 268
            }
          }
        }
        """;

    private const string LegacyWithSource = """
        {
          "SchemaVersion": 2,
          "Profiles": {
            "Work": [
              { "Value": 18, "VCPCode": "60", "Monitor": "TopLeft" }
            ]
          },
          "Monitors": {
            "TopLeft": {
              "EdidSerial": "1002",
              "Model": "Q27G2G4",
              "Uid": 268
            }
          }
        }
        """;

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "ddcmux-first-run-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    public static TheoryData<string[], bool> ProfileCommands =>
        new()
        {
            { [], false },
            { ["switch", "Work", "--no-verify"], true },
            { ["toggle", "Home", "Work"], false },
            { ["status"], false },
            { ["reconcile"], false },
            { ["reconcile", "Work"], false }
        };

    [Theory]
    [MemberData(nameof(ProfileCommands))]
    public void ProfileCommandsStartSetupWithOnlySetupArguments(
        string[] commandLine,
        bool expectedNoVerify)
    {
        var context = new CommandContext(
            new DdcMuxConfig(),
            PathFor("config.json"),
            FakeHardware.ThreeMonitorRig());
        ParsedArgs? setupArgs = null;
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (args, suppliedContext) =>
            {
                setupArgs = args;
                Assert.Same(context, suppliedContext);
                return ExitCode.Ok;
            };

            Assert.Equal((int)ExitCode.Ok, Program.Run(commandLine, () => context));
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.NotNull(setupArgs);
        Assert.Equal("setup", setupArgs.Command);
        Assert.Empty(setupArgs.Operands);
        Assert.Equal(expectedNoVerify, setupArgs.NoVerify);
        Assert.False(setupArgs.Json);
        Assert.False(setupArgs.Help);
    }

    [Theory]
    [MemberData(nameof(ProfileCommands))]
    public void JsonProfileCommandsRemainNonInteractive(
        string[] commandLine,
        bool _)
    {
        var contextCreated = false;
        var setupStarted = false;
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (_, _) =>
            {
                setupStarted = true;
                return ExitCode.Ok;
            };

            var output = CaptureConsole(() =>
                Assert.Equal(
                    (int)ExitCode.ConfigError,
                    Program.Run(
                        [.. commandLine, "--json"],
                        () =>
                        {
                            contextCreated = true;
                            return new CommandContext(
                                new DdcMuxConfig(),
                                PathFor("config.json"),
                                FakeHardware.ThreeMonitorRig());
                        })));

            var documentText = Assert.Single(
                output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            using var document = JsonDocument.Parse(documentText);
            Assert.Contains(
                "interactive",
                document.RootElement.GetProperty("error").GetString() ?? "",
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.True(contextCreated);
        Assert.False(setupStarted);
    }

    [Fact]
    public void PartialRuntimePathOverrideFailsAsJsonBeforeConfigOrHardwareAccess()
    {
        const string originalConfig = """
            {
              "schemaVersion": 3,
              "sources": ["Work"],
              "monitors": []
            }
            """;
        const string originalLegacy = "legacy sentinel";
        var configPath = PathFor("isolated/native/config.json");
        var legacyPath = PathFor("isolated/legacy/config.json");
        Write(configPath, originalConfig);
        Write(legacyPath, originalLegacy);
        var hardwareFactoryCalls = 0;
        var values = new Dictionary<string, string?>
        {
            [CommandPaths.ConfigPathEnvironmentVariable] = configPath
        };

        CapturedOutput output;
        using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            output = CaptureConsole(() =>
                Assert.Equal(
                    (int)ExitCode.ConfigError,
                    Program.Run(
                        ["status", "--json"],
                        () => CommandContext.CreateWithDeferredMigration(
                            name => values.TryGetValue(name, out var value) ? value : null,
                            () =>
                            {
                                hardwareFactoryCalls++;
                                return OneMonitor();
                            }))));
        }

        var documentText = Assert.Single(
            output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = JsonDocument.Parse(documentText);
        Assert.Equal(
            (int)ExitCode.ConfigError,
            document.RootElement.GetProperty("exitCode").GetInt32());
        var error = document.RootElement.GetProperty("error").GetString() ?? "";
        Assert.Contains(
            CommandPaths.ConfigPathEnvironmentVariable,
            error,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            CommandPaths.LegacyPathEnvironmentVariable,
            error,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("both be set", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardwareFactoryCalls);
        Assert.Equal(originalConfig, File.ReadAllText(configPath));
        Assert.Equal(originalLegacy, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void DeviceNamespaceRuntimeOverridesFailAsJsonBeforeConfigOrHardwareAccess()
    {
        const string originalConfig = """
            {
              "schemaVersion": 3,
              "sources": ["Work"],
              "monitors": []
            }
            """;
        const string originalLegacy = "legacy sentinel";
        var configPath = PathFor("device/native/config.json");
        var legacyPath = PathFor("device/legacy/config.json");
        Write(configPath, originalConfig);
        Write(legacyPath, originalLegacy);
        var hardwareFactoryCalls = 0;
        var values = new Dictionary<string, string?>
        {
            [CommandPaths.ConfigPathEnvironmentVariable] = $@"\\?\{configPath}",
            [CommandPaths.LegacyPathEnvironmentVariable] = $@"\\?\{legacyPath}"
        };

        CapturedOutput output;
        using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            output = CaptureConsole(() =>
                Assert.Equal(
                    (int)ExitCode.ConfigError,
                    Program.Run(
                        ["status", "--json"],
                        () => CommandContext.CreateWithDeferredMigration(
                            name => values.TryGetValue(name, out var value) ? value : null,
                            () =>
                            {
                                hardwareFactoryCalls++;
                                return OneMonitor();
                            }))));
        }

        var documentText = Assert.Single(
            output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = JsonDocument.Parse(documentText);
        Assert.Equal(
            (int)ExitCode.ConfigError,
            document.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains(
            "device namespace",
            document.RootElement.GetProperty("error").GetString() ?? "",
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardwareFactoryCalls);
        Assert.Equal(originalConfig, File.ReadAllText(configPath));
        Assert.Equal(originalLegacy, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void NtNamespaceRuntimeOverridesFailAsJsonBeforeConfigOrHardwareAccess()
    {
        const string originalConfig = """
            {
              "schemaVersion": 3,
              "sources": ["Work"],
              "monitors": []
            }
            """;
        const string originalLegacy = "legacy sentinel";
        var configPath = PathFor("nt-namespace/native/config.json");
        var legacyPath = PathFor("nt-namespace/legacy/config.json");
        Write(configPath, originalConfig);
        Write(legacyPath, originalLegacy);
        var hardwareFactoryCalls = 0;
        var values = new Dictionary<string, string?>
        {
            [CommandPaths.ConfigPathEnvironmentVariable] = $@"\??\{configPath}",
            [CommandPaths.LegacyPathEnvironmentVariable] = $@"\??\{legacyPath}"
        };

        CapturedOutput output;
        using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            output = CaptureConsole(() =>
                Assert.Equal(
                    (int)ExitCode.ConfigError,
                    Program.Run(
                        ["status", "--json"],
                        () => CommandContext.CreateWithDeferredMigration(
                            name => values.TryGetValue(name, out var value) ? value : null,
                            () =>
                            {
                                hardwareFactoryCalls++;
                                return OneMonitor();
                            }))));
        }

        var documentText = Assert.Single(
            output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = JsonDocument.Parse(documentText);
        Assert.Equal(
            (int)ExitCode.ConfigError,
            document.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains(
            "local drive absolute path",
            document.RootElement.GetProperty("error").GetString() ?? "",
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardwareFactoryCalls);
        Assert.Equal(originalConfig, File.ReadAllText(configPath));
        Assert.Equal(originalLegacy, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void HelpOnAProfileCommandDoesNotCreateAContextOrStartSetup()
    {
        var contextCreated = false;
        var setupStarted = false;
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (_, _) =>
            {
                setupStarted = true;
                return ExitCode.Ok;
            };

            Assert.Equal(
                (int)ExitCode.Ok,
                Program.Run(
                    ["switch", "Work", "--help"],
                    () =>
                    {
                        contextCreated = true;
                        throw new InvalidOperationException("help must not create a context");
                    }));
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.False(contextCreated);
        Assert.False(setupStarted);
    }

    [Fact]
    public void CancellingLegacyOnlyFirstRunThroughProgramLeavesBothConfigPathsUntouched()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithoutSources);
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (args, context) =>
                SetupCommand.Run(
                    args,
                    context,
                    new ScriptedWizardIo(new WizardAction.Cancel()),
                    NullIdentifier.Instance);

            Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(
                    ["switch", "Work"],
                    () => CommandContext.CreateWithDeferredMigration(
                        configPath,
                        legacyPath,
                        FakeHardware.ThreeMonitorRig())));
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.False(File.Exists(configPath));
        Assert.Equal(LegacyWithoutSources, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void CancellingFirstRunThroughProgramPreservesExistingNativeConfigBytes()
    {
        const string originalConfig = """
            {
              "schemaVersion": 3,
              "sources": [],
              "monitors": []
            }
            """;
        var legacyPath = PathFor("missing-legacy.json");
        var configPath = PathFor("native/config.json");
        Write(configPath, originalConfig);
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (args, context) =>
                SetupCommand.Run(
                    args,
                    context,
                    new ScriptedWizardIo(new WizardAction.Cancel()),
                    NullIdentifier.Instance);

            Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(
                    ["reconcile", "Work"],
                    () => CommandContext.CreateWithDeferredMigration(
                        configPath,
                        legacyPath,
                        FakeHardware.ThreeMonitorRig())));
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.Equal(originalConfig, File.ReadAllText(configPath));
    }

    [Fact]
    public void SuccessfulLegacyOnlyFirstRunPublishesTheNativeConfigAfterTheWizard()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithoutSources);
        var hardware = OneMonitor();
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (args, context) =>
                SetupCommand.Run(
                    args,
                    context,
                    new ScriptedWizardIo(
                        new WizardAction.Apply(new LabelInput(15, null)),
                        new WizardAction.Apply(new LabelInput(16, null)),
                        new WizardAction.Apply(new LabelInput(18, null)),
                        new WizardAction.Apply(new Next()),
                        new WizardAction.Save()),
                    NullIdentifier.Instance);

            Assert.Equal(
                (int)ExitCode.Ok,
                Program.Run(
                    ["switch", "Work"],
                    () => CommandContext.CreateWithDeferredMigration(configPath, legacyPath, hardware)));
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.Equal(LegacyWithoutSources, File.ReadAllText(legacyPath));
        var saved = ConfigStore.Load(configPath);
        Assert.Equal(["This PC"], saved.Sources);
        Assert.Equal("1002", Assert.Single(saved.Monitors).EdidSerial);
        Assert.Equal(
            ["config.json"],
            Directory.EnumerateFiles(Path.GetDirectoryName(configPath)!)
                .Select(path => Path.GetFileName(path)!)
                .ToArray());
    }

    [Fact]
    public void SuccessfulLegacyOnlyStatusPublishesTheNativeConfigBeforeRunning()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithSource);

        Assert.Equal(
            (int)ExitCode.Ok,
            Program.Run(
                ["status"],
                () => CommandContext.CreateWithDeferredMigration(configPath, legacyPath, OneMonitor())));

        Assert.True(File.Exists(configPath));
        Assert.Equal(["Work"], ConfigStore.Load(configPath).Sources);
        Assert.Equal(LegacyWithSource, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void DeferredMigrationContextCanBeReusedAfterPublication()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithSource);
        var context = CommandContext.CreateWithDeferredMigration(configPath, legacyPath, OneMonitor());

        context.PublishPendingMigration();
        context.PublishPendingMigration();
        context.Config.DesiredSource = "Work";
        context.SaveConfig();
        context.Config.DesiredSource = "Home";
        context.SaveConfig();

        Assert.Equal("Home", ConfigStore.Load(configPath).DesiredSource);
        Assert.Equal(LegacyWithSource, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void ConcurrentNativeUpdateAfterMigrationPublicationIsPreservedAndReportedAsJson()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithSource);
        var concurrent = new DdcMuxConfig
        {
            Sources = ["Concurrent"],
            DesiredSource = "Concurrent",
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Concurrent",
                    EdidSerial = "other",
                    Inputs = [new InputMapping { Value = 17, Label = "Concurrent" }]
                }
            ]
        };
        byte[]? concurrentBytes = null;
        var hardware = new PublishingHardware(
            OneMonitor(),
            () =>
            {
                ConfigStore.Save(concurrent, configPath);
                concurrentBytes = File.ReadAllBytes(configPath);
            });

        var output = CaptureConsole(() =>
            Assert.Equal(
                (int)ExitCode.Partial,
                Program.Run(
                    ["switch", "Work", "--json"],
                    () => CommandContext.CreateWithDeferredMigration(configPath, legacyPath, hardware))));

        // The panel was already switched, so stdout reports that and stderr explains the save.
        using var document = JsonDocument.Parse(output.Stdout);
        Assert.Equal(
            "Applied",
            Assert.Single(document.RootElement.GetProperty("results").EnumerateArray())
                .GetProperty("outcome").GetString());
        Assert.Contains(
            "changed while this command was running",
            output.Stderr,
            StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(concurrentBytes);
        Assert.Equal(concurrentBytes, File.ReadAllBytes(configPath));
        Assert.Equal(LegacyWithSource, File.ReadAllText(legacyPath));
    }

    [Fact]
    public void ConcurrentNativePublicationDuringFirstRunSetupIsPreservedAndReported()
    {
        var legacyPath = PathFor("legacy.json");
        var configPath = PathFor("native/config.json");
        Write(legacyPath, LegacyWithoutSources);
        var concurrent = new DdcMuxConfig
        {
            Sources = ["Concurrent"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Concurrent",
                    EdidSerial = "other",
                    Inputs = [new InputMapping { Value = 17, Label = "Concurrent" }]
                }
            ]
        };
        var original = FirstRun.SetupRunner;
        var originalConsole = AnsiConsole.Console;

        try
        {
            FirstRun.SetupRunner = (args, context) =>
                SetupCommand.Run(
                    args,
                    context,
                    new PublishingWizardIo(
                        configPath,
                        concurrent,
                        new ScriptedWizardIo(
                            new WizardAction.Apply(new LabelInput(15, null)),
                            new WizardAction.Apply(new LabelInput(16, null)),
                            new WizardAction.Apply(new LabelInput(18, null)),
                            new WizardAction.Apply(new Next()),
                            new WizardAction.Save())),
                    NullIdentifier.Instance);

            AnsiConsole.Record();
            Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(
                    ["switch", "Work"],
                    () => CommandContext.CreateWithDeferredMigration(
                        configPath,
                        legacyPath,
                        OneMonitor())));

            Assert.Contains(
                "changed while this command was running",
                AnsiConsole.ExportText(),
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            FirstRun.SetupRunner = original;
            AnsiConsole.Console = originalConsole;
        }

        Assert.Equal(["Concurrent"], ConfigStore.Load(configPath).Sources);
        Assert.Equal(LegacyWithoutSources, File.ReadAllText(legacyPath));
    }

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static FakeHardware OneMonitor()
    {
        var panel = new FakeHardware.Panel
        {
            Identity = new MonitorIdentity("1002", "Q27G2G4", 268),
            GdiName = @"\\.\DISPLAY17",
            Bounds = new ScreenBounds(0, 0, 1920, 1080)
        };
        panel.Values[VcpCode.InputSelect] = 17;
        return new FakeHardware().Add(panel);
    }

    private static CapturedOutput CaptureConsole(Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalJson = Reporter.UseJson;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            action();
            return new CapturedOutput(stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = originalJson;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record CapturedOutput(string Stdout, string Stderr);

    private sealed class PublishingHardware(FakeHardware inner, Action publish) : IMonitorHardware
    {
        private bool _published;

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            if (!_published)
            {
                publish();
                _published = true;
            }

            return inner.Enumerate();
        }

        public VcpReading Read(MonitorRef monitor, byte code) => inner.Read(monitor, code);

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes) =>
            inner.ReadMany(monitor, codes);

        public bool Write(MonitorRef monitor, byte code, uint value) =>
            inner.Write(monitor, code, value);

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);
    }

    private sealed class PublishingWizardIo(
        string configPath,
        DdcMuxConfig concurrent,
        ScriptedWizardIo inner) : IWizardIo
    {
        private bool _published;

        public string AskThisPcName(string suggested) => inner.AskThisPcName(suggested);

        public WizardAction Next(SetupModel model)
        {
            var action = inner.Next(model);
            if (!_published && action is WizardAction.Save)
            {
                ConfigStore.Save(concurrent, configPath);
                _published = true;
            }

            return action;
        }

        public void Report(string message) => inner.Report(message);

        public void ReportProbe(ProbeResult result) => inner.ReportProbe(result);

        public void SetIdentificationActive(bool active) => inner.SetIdentificationActive(active);
    }
}
