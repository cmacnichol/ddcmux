using System.Text.Json;
using DdcMux.Cli.Setup;
using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.TestSupport;
using Spectre.Console;
using static DdcMux.Core.Setup.SetupCommand;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class SetupCommandTests : IDisposable
{
    private readonly string _configPath =
        Path.Combine(Path.GetTempPath(), "ddcmux-setup-" + Guid.NewGuid() + ".json");

    public void Dispose()
    {
        if (File.Exists(_configPath))
            File.Delete(_configPath);
    }

    [Fact]
    public void ACompletedWalkWritesAValidConfigToDisk()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = CompletedWalk();

        var exit = SetupCommand.Run(Args(), Context(hardware), io, new FakeIdentifier());

        Assert.Equal(ExitCode.Ok, exit);
        Assert.True(File.Exists(_configPath));

        var saved = ConfigStore.Load(_configPath);
        Assert.Equal(4, saved.SchemaVersion);
        Assert.Equal(3, saved.Monitors.Count);
        Assert.Equal(["This PC"], saved.Sources);
        Assert.Equal("This PC", saved.FindByAlias("TopLeft")!.LabelForInput(17));
    }

    [Fact]
    public void CancellingWritesNothing()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        var exit = SetupCommand.Run(
            Args(),
            Context(hardware),
            new ScriptedWizardIo(new WizardAction.Cancel()),
            new FakeIdentifier());

        Assert.Equal(ExitCode.ConfigError, exit);
        Assert.False(File.Exists(_configPath));
    }

    [Fact]
    public void SetupWithNoMonitorsDetectedReportsNoHardwareAndWritesNothing()
    {
        var exit = SetupCommand.Run(
            Args(),
            Context(new FakeHardware()),
            new ScriptedWizardIo(),
            new FakeIdentifier());

        Assert.Equal(ExitCode.NoHardware, exit);
        Assert.False(File.Exists(_configPath));
    }

    [Fact]
    public void SetupRefusesJsonBeforeEnumeratingHardware()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var output = CaptureConsole(() =>
            Assert.Equal(
                ExitCode.ConfigError,
                SetupCommand.Run(
                    Args(json: true),
                    Context(hardware),
                    new ScriptedWizardIo(),
                    new FakeIdentifier())));

        var documentText = Assert.Single(
            output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var document = JsonDocument.Parse(documentText);
        Assert.Equal(
            (int)ExitCode.ConfigError,
            document.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains(
            "interactive",
            document.RootElement.GetProperty("error").GetString() ?? "",
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.False(File.Exists(_configPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetupOperandsAreRejectedBeforeHardwareOrWizardActivity(bool json)
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var io = new TrackingWizardIo();

        var output = CaptureConsole(() =>
            Assert.Equal(
                ExitCode.ConfigError,
                SetupCommand.Run(
                    Args(json, "unexpected"),
                    Context(hardware),
                    io,
                    new FakeIdentifier())));

        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.ReadCalls);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.Equal(0, io.Actions);
        Assert.False(File.Exists(_configPath));

        if (json)
        {
            var documentText = Assert.Single(
                output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            using var document = JsonDocument.Parse(documentText);
            Assert.Equal("Usage: ddcmux setup", document.RootElement.GetProperty("error").GetString());
            Assert.Equal(
                (int)ExitCode.ConfigError,
                document.RootElement.GetProperty("exitCode").GetInt32());
        }
    }

    [Fact]
    public void SetupOperandsAreRejectedBeforeTryingToAcquireTheHardwareLock()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var handle));
            using (handle)
            {
                acquired.Set();
                release.Wait();
            }
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));

        try
        {
            Assert.Equal(
                ExitCode.ConfigError,
                SetupCommand.Run(Args(operands: ["unexpected"])));
        }
        finally
        {
            release.Set();
            Assert.True(owner.Join(TimeSpan.FromSeconds(2)));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DuplicateLiveOrSavedSerialsFailBeforePromptWriteOrSave(bool duplicateLive)
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var config = new DdcMuxConfig();

        if (duplicateLive)
        {
            var duplicate = new FakeHardware.Panel
            {
                Identity = new MonitorIdentity("1002", "Duplicate", 999),
                GdiName = @"\\.\DISPLAY99",
                Bounds = new ScreenBounds(9000, 0, 1920, 1080)
            };
            duplicate.Values[VcpCode.InputSelect] = 17;
            duplicate.Values[VcpCode.Brightness] = 50;
            hardware.Add(duplicate);
        }
        else
        {
            config.Monitors =
            [
                new MonitorConfig { Alias = "First", EdidSerial = "1002" },
                new MonitorConfig { Alias = "Duplicate", EdidSerial = "1002" }
            ];
        }

        var io = new TrackingWizardIo();
        var identifier = new FakeIdentifier();

        Assert.Throws<SetupException>(() =>
            SetupCommand.Run(Args(), Context(hardware, config), io, identifier));

        Assert.Equal(0, io.Actions);
        Assert.Empty(identifier.Identified);
        Assert.Equal(0, identifier.Active);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.False(File.Exists(_configPath));

        if (!duplicateLive)
        {
            Assert.Equal(0, hardware.EnumerateCalls);
            Assert.Equal(0, hardware.ReadCalls);
            Assert.Equal(0, hardware.CapabilitiesCalls);
        }
    }

    [Fact]
    public void ReRunningSetupKeepsAConfiguredMonitorThatIsPoweredOff()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        hardware.PanelBySerial("DEMO000001").Absent = true;

        var existing = new DdcMuxConfig
        {
            Sources = ["This PC"],
            Monitors =
            [
                new MonitorConfig
                {
                    Alias = "Main",
                    EdidSerial = "DEMO000001",
                    Model = "Odyssey G95NC",
                    Uid = 256,
                    Inputs = [new InputMapping { Value = 15, Label = "This PC" }]
                }
            ]
        };
        var io = new ScriptedWizardIo(
            new WizardAction.Apply(new LabelInput(15, null)),
            new WizardAction.Apply(new LabelInput(16, null)),
            new WizardAction.Apply(new LabelInput(18, null)),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new LabelInput(16, null)),
            new WizardAction.Apply(new LabelInput(17, null)),
            new WizardAction.Apply(new LabelInput(18, null)),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

        var exit = SetupCommand.Run(
            Args(),
            Context(hardware, existing),
            io,
            new FakeIdentifier());

        Assert.Equal(ExitCode.Ok, exit);
        Assert.NotNull(ConfigStore.Load(_configPath).FindBySerial("DEMO000001"));
    }

    [Fact]
    public void SetupWritesNothingToHardwareWhenNoInputIsProbed()
    {
        var hardware = FakeHardware.ThreeMonitorRig();

        Assert.Equal(
            ExitCode.Ok,
            SetupCommand.Run(Args(), Context(hardware), CompletedWalk(), new FakeIdentifier()));

        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void TestableOverloadDoesNotAcquireTheGlobalHardwareLock()
    {
        var hardware = new FakeHardware();
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Exception? ownerFailure = null;
        var owner = new Thread(() =>
        {
            try
            {
                Assert.True(HardwareLock.TryAcquire(TimeSpan.FromSeconds(1), out var heldLock));
                using (heldLock)
                {
                    acquired.Set();
                    release.Wait();
                }
            }
            catch (Exception exception)
            {
                ownerFailure = exception;
                acquired.Set();
            }
        });
        owner.Start();
        Assert.True(acquired.Wait(TimeSpan.FromSeconds(2)));
        Assert.Null(ownerFailure);

        try
        {
            var exit = SetupCommand.Run(
                Args(),
                Context(hardware),
                new ScriptedWizardIo(),
                new FakeIdentifier());

            Assert.Equal(ExitCode.NoHardware, exit);
        }
        finally
        {
            release.Set();
            Assert.True(owner.Join(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public void BareDdcMuxWithNoProfileRoutesToTheWizardWhileHoldingTheHardwareLock()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = Context(hardware);
        var launched = false;
        var runnerObservedLock = false;
        var original = FirstRun.SetupRunner;
        var originalJson = Reporter.UseJson;

        try
        {
            FirstRun.SetupRunner = (_, suppliedContext) =>
            {
                launched = true;
                Assert.Same(context, suppliedContext);
                runnerObservedLock = IsHardwareLockHeldByAnotherThread();
                return ExitCode.Ok;
            };

            Assert.Equal((int)ExitCode.Ok, Program.Run([], () => context));
        }
        finally
        {
            FirstRun.SetupRunner = original;
            Reporter.UseJson = originalJson;
        }

        Assert.True(launched, "A bare invocation with no profile did not route to setup.");
        Assert.True(runnerObservedLock, "First-run setup must reuse the caller's hardware lock.");
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Theory]
    [InlineData("setup")]
    [InlineData]
    public void WithoutAnInteractiveTerminalSetupIsRefusedWithoutTouchingMonitors(params string[] args)
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = Context(hardware);
        var original = SetupCommand.CanPrompt;
        var originalConsole = AnsiConsole.Console;

        try
        {
            SetupCommand.CanPrompt = () => false;
            AnsiConsole.Record();

            Assert.Equal((int)ExitCode.ConfigError, Program.Run(args, () => context));

            var shown = string.Join(' ', AnsiConsole.ExportText().Split(
                (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("needs an interactive terminal", shown, StringComparison.Ordinal);
        }
        finally
        {
            SetupCommand.CanPrompt = original;
            AnsiConsole.Console = originalConsole;
        }

        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.WriteCalls);
        Assert.False(File.Exists(_configPath));
    }

    [Fact]
    public void BareDdcMuxWithNoProfileAndJsonEmitsOneErrorWithoutStartingTheWizard()
    {
        var hardware = FakeHardware.ThreeMonitorRig();
        var context = Context(hardware);
        var launched = false;
        var original = FirstRun.SetupRunner;

        try
        {
            FirstRun.SetupRunner = (_, _) =>
            {
                launched = true;
                return ExitCode.Ok;
            };

            var output = CaptureConsole(() =>
                Assert.Equal(
                    (int)ExitCode.ConfigError,
                    Program.Run(["--json"], () => context)));

            var documentText = Assert.Single(
                output.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            using var document = JsonDocument.Parse(documentText);
            Assert.Equal(
                (int)ExitCode.ConfigError,
                document.RootElement.GetProperty("exitCode").GetInt32());
            Assert.Contains(
                "interactive",
                document.RootElement.GetProperty("error").GetString() ?? "",
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            FirstRun.SetupRunner = original;
        }

        Assert.False(launched, "--json must never start an interactive wizard.");
        Assert.Equal(0, hardware.EnumerateCalls);
        Assert.Equal(0, hardware.WriteCalls);
    }

    [Fact]
    public void ProgramDispatchesSetupJsonToTheSetupCommandWithoutCreatingAContext()
    {
        var contextCreated = false;

        var output = CaptureConsole(() =>
            Assert.Equal(
                (int)ExitCode.ConfigError,
                Program.Run(
                    ["setup", "--json"],
                    () =>
                    {
                        contextCreated = true;
                        throw new InvalidOperationException("context must not be created");
                    })));

        using var document = JsonDocument.Parse(output.Stdout);
        Assert.Contains(
            "'ddcmux setup' is interactive",
            document.RootElement.GetProperty("error").GetString() ?? "",
            StringComparison.Ordinal);
        Assert.False(contextCreated);
    }

    [Fact]
    public void SetupDoesNotRequireAProfile()
    {
        Assert.False(FirstRun.RequiresProfile("setup"));
    }

    private CommandContext Context(FakeHardware hardware, DdcMuxConfig? config = null) =>
        new(config ?? new DdcMuxConfig(), _configPath, hardware);

    private static ParsedArgs Args(bool json = false, params string[] operands) =>
        new("setup", operands, NoVerify: false, Json: json, Help: false);

    private static ScriptedWizardIo CompletedWalk() =>
        new(
            new WizardAction.Apply(new SetAlias("TopLeft")),
            new WizardAction.Apply(new LabelInput(15, null)),
            new WizardAction.Apply(new LabelInput(16, null)),
            new WizardAction.Apply(new LabelInput(18, null)),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new SetAlias("TopRight")),
            new WizardAction.Apply(new LabelInput(16, null)),
            new WizardAction.Apply(new LabelInput(17, null)),
            new WizardAction.Apply(new LabelInput(18, null)),
            new WizardAction.Apply(new Next()),
            new WizardAction.Apply(new SetAlias("Main")),
            new WizardAction.Apply(new LabelInput(16, null)),
            new WizardAction.Apply(new LabelInput(17, null)),
            new WizardAction.Apply(new LabelInput(18, null)),
            new WizardAction.Apply(new Next()),
            new WizardAction.Save());

    private static bool IsHardwareLockHeldByAnotherThread()
    {
        var acquired = false;
        var probe = new Thread(() =>
        {
            acquired = HardwareLock.TryAcquire(TimeSpan.Zero, out var probeLock);
            probeLock?.Dispose();
        });
        probe.Start();
        Assert.True(probe.Join(TimeSpan.FromSeconds(2)));
        return !acquired;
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

    private sealed class TrackingWizardIo : IWizardIo
    {
        public int Actions { get; private set; }

        public string AskThisPcName(string suggested)
        {
            Actions++;
            return suggested;
        }

        public WizardAction Next(SetupModel model)
        {
            Actions++;
            return new WizardAction.Cancel();
        }

        public void Report(string message) => Actions++;

        public void ReportProbe(ProbeResult result) => Actions++;
    }
}
