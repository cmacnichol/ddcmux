using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

[Collection("AnsiConsole")]
public sealed class InputConfigIsolationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ddcmux-input-isolation-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SwitchIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["switch", "work", "--json", "--no-verify"],
            SwitchJson,
            ["Enumerate", "Enumerate", "Write:DISPLAY17:60:18"],
            [@"\\.\DISPLAY17|60|18"],
            "Work");
    }

    [Fact]
    public void BareCycleIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["--json", "--no-verify"],
            SwitchJson,
            ["Enumerate", "Enumerate", "Read:DISPLAY17:60", "Enumerate", "Write:DISPLAY17:60:18"],
            [@"\\.\DISPLAY17|60|18"],
            "Work");
    }

    [Fact]
    public void ProfileIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["profile", "work", "--json", "--no-verify"],
            SwitchJson,
            ["Enumerate", "Enumerate", "Write:DISPLAY17:60:18"],
            [@"\\.\DISPLAY17|60|18"],
            "Work");
    }

    [Fact]
    public void ToggleIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["toggle", "Home", "Work", "--json", "--no-verify"],
            SwitchJson,
            ["Enumerate", "Enumerate", "Read:DISPLAY17:60", "Enumerate", "Write:DISPLAY17:60:18"],
            [@"\\.\DISPLAY17|60|18"],
            "Work");
    }

    [Fact]
    public void StatusIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["status", "--json"],
            "{\"desiredSource\":\"Home\",\"monitors\":[{\"alias\":\"Desk\",\"model\":\"Q27G2G4\",\"value\":17,\"source\":\"Home\",\"reachable\":true}]}" +
            Environment.NewLine,
            ["Enumerate", "Read:DISPLAY17:60"],
            [],
            "Home");
    }

    [Fact]
    public void ReconcileIgnoresInvalidOpaqueSettingsProfilesAndPreservesTheInputContract()
    {
        AssertInputCommand(
            ["reconcile", "work", "--json", "--no-verify"],
            SwitchJson,
            ["Enumerate", "Read:DISPLAY17:60", "Write:DISPLAY17:60:18"],
            [@"\\.\DISPLAY17|60|18"],
            "Work");
    }

    [Fact]
    public void ExistingInputConfigIsDeserializedOnceWithoutConstructingTypedProfiles()
    {
        var configPath = WriteConfig();
        var loadCalls = 0;

        var context = CommandContext.CreateWithDeferredMigration(
            configPath,
            Path.Combine(_directory, "legacy.json"),
            OneMonitor(),
            path =>
            {
                loadCalls++;
                return ConfigStore.LoadInputForUpdate(path);
            });

        Assert.Equal(1, loadCalls);
        Assert.Empty(context.Config.SettingsProfiles);
        Assert.Equal(["Home", "Work"], context.Config.Sources);
        Assert.Equal("Home", context.Config.DesiredSource);
    }

    [Fact]
    public void SettingsCommandsRejectInvalidSettingsProfilesWhileBareInputCommandsContinue()
    {
        var configPath = WriteConfig();
        var legacyPath = Path.Combine(_directory, "legacy.json");
        var hardware = OneMonitor();

        var inputOutput = Capture(() => Assert.Equal(
            (int)ExitCode.Ok,
            Program.Run(
                ["--json", "--no-verify"],
                () => CommandContext.CreateWithDeferredMigration(configPath, legacyPath, hardware))));

        Assert.Equal(SwitchJson, inputOutput.Stdout);
        Assert.Equal(string.Empty, inputOutput.Stderr);

        var output = Capture(() => Assert.Equal(
            (int)ExitCode.ConfigError,
            Program.Run(
                ["settings", "inspect", "Desk", "--json"],
                () => CommandContext.CreateWithDeferredMigration(configPath, legacyPath, hardware),
                () => CommandContext.CreateFullForUpdate(configPath, legacyPath, hardware))));

        using var json = JsonDocument.Parse(output.Stdout);
        Assert.Equal(2, json.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("settingsProfiles", json.RootElement.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("settingsProfiles", output.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private string WriteConfig()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "config.json");
        var profiles = Enumerable.Range(0, 1_000)
            .Select(index => index == 999
                ? (object)new
                {
                    name = (object)new { index },
                    monitors = (object)"not-an-array"
                }
                : new
                {
                    name = "",
                    monitors = Array.Empty<object>()
                })
            .ToArray();
        var document = new
        {
            schemaVersion = 4,
            sources = new[] { "Home", "Work" },
            desiredSource = "Home",
            monitors = new[]
            {
                new
                {
                    alias = "Desk",
                    edidSerial = "1002",
                    model = "Q27G2G4",
                    uid = 268,
                    inputs = new[]
                    {
                        new { value = 17, label = "Home" },
                        new { value = 18, label = "Work" }
                    }
                }
            },
            settingsProfiles = profiles
        };

        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(document));
        return path;
    }

    private void AssertInputCommand(
        string[] args,
        string expectedJson,
        IReadOnlyList<string> expectedTrace,
        IReadOnlyList<string> expectedWrites,
        string expectedDesiredSource)
    {
        var configPath = WriteConfig();
        var inner = OneMonitor();
        var hardware = new TraceHardware(inner);
        using var before = JsonDocument.Parse(File.ReadAllBytes(configPath));
        var originalProfiles = before.RootElement.GetProperty("settingsProfiles").Clone();

        var output = Capture(() => Assert.Equal(
            (int)ExitCode.Ok,
            Program.Run(
                args,
                () => CommandContext.CreateWithDeferredMigration(
                    configPath,
                    Path.Combine(_directory, "legacy.json"),
                    hardware))));

        Assert.Equal(expectedJson, output.Stdout);
        Assert.Equal(string.Empty, output.Stderr);
        Assert.Equal(expectedTrace, hardware.Trace);
        Assert.Equal(
            expectedWrites,
            inner.WriteLog.Select(write =>
                $"{write.GdiName}|{write.Code:X2}|{write.Value}").ToArray());

        using var saved = JsonDocument.Parse(File.ReadAllBytes(configPath));
        Assert.Equal(expectedDesiredSource, saved.RootElement.GetProperty("desiredSource").GetString());
        var profiles = saved.RootElement.GetProperty("settingsProfiles");
        Assert.True(
            JsonElement.DeepEquals(originalProfiles, profiles),
            "input-path saves must retain settingsProfiles as opaque JSON, including invalid entries");
        Assert.Equal(1_000, profiles.GetArrayLength());
        Assert.Equal(string.Empty, profiles[0].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Array, profiles[0].GetProperty("monitors").ValueKind);
        Assert.Equal(JsonValueKind.Object, profiles[999].GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.String, profiles[999].GetProperty("monitors").ValueKind);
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

    private static CapturedOutput Capture(Action action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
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
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed record CapturedOutput(string Stdout, string Stderr);

    private const string SwitchJson =
        "{\"anyFailed\":false,\"results\":[{\"alias\":\"Desk\",\"vcp\":\"60\",\"target\":18,\"outcome\":\"Applied\",\"detail\":\"not verified (--no-verify)\"}]}\r\n";

    private sealed class TraceHardware(IMonitorHardware inner) : IMonitorHardware
    {
        public List<string> Trace { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate()
        {
            Trace.Add("Enumerate");
            return inner.Enumerate();
        }

        public VcpReading Read(MonitorRef monitor, byte code)
        {
            Trace.Add($"Read:{MonitorName(monitor)}:{code:X2}");
            return inner.Read(monitor, code);
        }

        public IReadOnlyList<VcpReading> ReadMany(MonitorRef monitor, IReadOnlyList<byte> codes)
        {
            var readings = inner.ReadMany(monitor, codes);
            foreach (var reading in readings)
                Trace.Add($"Read:{MonitorName(monitor)}:{reading.Code:X2}");
            return readings;
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Trace.Add($"Write:{MonitorName(monitor)}:{code:X2}:{value}");
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) => inner.GetSupportedInputs(monitor);

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            inner.GetCapabilitiesString(monitor);

        private static string MonitorName(MonitorRef monitor) =>
            monitor.GdiName.Replace(@"\\.\", "", StringComparison.Ordinal);
    }
}
