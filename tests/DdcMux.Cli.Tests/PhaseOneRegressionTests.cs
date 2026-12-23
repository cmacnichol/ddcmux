using System.Text.Json;
using DdcMux.Core;
using DdcMux.TestSupport;

namespace DdcMux.Cli.Tests;

/// <summary>
/// Frozen Phase 1 command fixtures.  These deliberately run the public dispatcher so a Phase 2
/// context/parsing change cannot silently add hardware work or change the existing contract.
/// </summary>
[Collection("AnsiConsole")]
public sealed class PhaseOneRegressionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ddcmux-phase-one-regression-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [MemberData(nameof(PhaseOneFixtures))]
    public void PreservesTheFrozenPhaseOneInputCommandContract(PhaseOneFixture fixture)
    {
        var inner = OneMonitor();
        var hardware = new TraceHardware(inner);
        var configPath = Path.Combine(_directory, "config.json");
        var context = new CommandContext(Config(), configPath, hardware);

        var result = Capture(() => Program.Run(fixture.Args, () => context));

        Assert.Equal(fixture.ExitCode, result.ExitCode);
        Assert.Equal(fixture.Json, result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Equal(fixture.HardwareTrace, hardware.Trace);
        Assert.Equal(fixture.PlannedWrites, inner.WriteLog.Select(write =>
            $"{write.GdiName}|{write.Code:X2}|{write.Value}").ToArray());
        Assert.Equal(fixture.DesiredSource, context.Config.DesiredSource);

        using var output = JsonDocument.Parse(result.Stdout);
        Assert.Equal(fixture.Outcomes, OutcomeRows(output.RootElement));
    }

    public static TheoryData<PhaseOneFixture> PhaseOneFixtures => new()
    {
        SwitchFixture(
            ["--json", "--no-verify"],
            ["Enumerate", "Enumerate", "Read:DISPLAY17:60", "Enumerate", "Write:DISPLAY17:60:18"]),
        SwitchFixture(
            ["switch", "Work", "--json", "--no-verify"],
            ["Enumerate", "Enumerate", "Write:DISPLAY17:60:18"]),
        SwitchFixture(
            ["profile", "Work", "--json", "--no-verify"],
            ["Enumerate", "Enumerate", "Write:DISPLAY17:60:18"]),
        SwitchFixture(
            ["toggle", "Home", "Work", "--json", "--no-verify"],
            ["Enumerate", "Enumerate", "Read:DISPLAY17:60", "Enumerate", "Write:DISPLAY17:60:18"]),
        new(
            ["status", "--json"],
            0,
            "{\"desiredSource\":\"Home\",\"monitors\":[{\"alias\":\"Desk\",\"model\":\"Q27G2G4\",\"value\":17,\"source\":\"Home\",\"reachable\":true}]}" + Environment.NewLine,
            ["Enumerate", "Read:DISPLAY17:60"],
            [],
            "Home",
            ["Desk|Q27G2G4|17|Home|True"]),
        SwitchFixture(
            ["reconcile", "Work", "--json", "--no-verify"],
            ["Enumerate", "Read:DISPLAY17:60", "Write:DISPLAY17:60:18"])
    };

    private static PhaseOneFixture SwitchFixture(
        string[] args,
        IReadOnlyList<string> hardwareTrace) => new(
        args,
        ExitCode: 0,
        Json: "{\"anyFailed\":false,\"results\":[{\"alias\":\"Desk\",\"vcp\":\"60\",\"target\":18,\"outcome\":\"Applied\",\"detail\":\"not verified (--no-verify)\"}]}" + Environment.NewLine,
        HardwareTrace: hardwareTrace,
        PlannedWrites: [@"\\.\DISPLAY17|60|18"],
        DesiredSource: "Work",
        Outcomes: ["Desk|60|18|Applied|not verified (--no-verify)"]);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private static IReadOnlyList<string> OutcomeRows(JsonElement root) =>
        root.TryGetProperty("results", out var results)
            ? [.. results.EnumerateArray().Select(result => string.Join('|',
                result.GetProperty("alias").GetString(),
                result.GetProperty("vcp").GetString(),
                result.GetProperty("target").GetUInt32(),
                result.GetProperty("outcome").GetString(),
                result.GetProperty("detail").GetString()))]
            : [.. root.GetProperty("monitors").EnumerateArray().Select(monitor => string.Join('|',
                monitor.GetProperty("alias").GetString(),
                monitor.GetProperty("model").GetString(),
                monitor.GetProperty("value").GetUInt32(),
                monitor.GetProperty("source").GetString(),
                monitor.GetProperty("reachable").GetBoolean()))];

    private static DdcMuxConfig Config() => new()
    {
        Sources = { "Home", "Work" },
        DesiredSource = "Home",
        Monitors =
        {
            new MonitorConfig
            {
                Alias = "Desk", EdidSerial = "1002", Model = "Q27G2G4", Uid = 268,
                Inputs = { new() { Value = 17, Label = "Home" }, new() { Value = 18, Label = "Work" } }
            }
        }
    };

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

    private static CapturedRun Capture(Func<int> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            return new CapturedRun(action(), stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Reporter.UseJson = false;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    public sealed record PhaseOneFixture(
        string[] Args,
        int ExitCode,
        string Json,
        IReadOnlyList<string> HardwareTrace,
        IReadOnlyList<string> PlannedWrites,
        string? DesiredSource,
        IReadOnlyList<string> Outcomes);

    private sealed record CapturedRun(int ExitCode, string Stdout, string Stderr);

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
            Trace.Add($"ReadMany:{MonitorName(monitor)}:{string.Join(',', codes.Select(code => code.ToString("X2")))}");
            return inner.ReadMany(monitor, codes);
        }

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Trace.Add($"Write:{MonitorName(monitor)}:{code:X2}:{value}");
            return inner.Write(monitor, code, value);
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor)
        {
            Trace.Add($"GetSupportedInputs:{MonitorName(monitor)}");
            return inner.GetSupportedInputs(monitor);
        }

        public string? GetCapabilitiesString(MonitorRef monitor)
        {
            Trace.Add($"GetCapabilitiesString:{MonitorName(monitor)}");
            return inner.GetCapabilitiesString(monitor);
        }

        private static string MonitorName(MonitorRef monitor) =>
            monitor.GdiName.Replace(@"\\.\", "", StringComparison.Ordinal);
    }
}
