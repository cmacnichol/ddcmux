using DdcMux.Core;
using DdcMux.Hardware;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using Xunit.Abstractions;

namespace DdcMux.Hardware.Tests;

public sealed class VcpCharacterizationSafetyTests
{
    [Fact]
    public void CharacterizationFactRequiresTheExplicitHardwareOptIn()
    {
        var attribute = new VcpCharacterizationFactAttribute(
            isWindows: true,
            _ => null);

        Assert.Contains(
            VcpCharacterizationFactAttribute.HardwareOptInEnvironmentVariable,
            attribute.Skip,
            StringComparison.Ordinal);
    }

    [Fact]
    public void CharacterizationFactRequiresEveryCommandSpecificArgument()
    {
        var variables = new Dictionary<string, string>
        {
            [VcpCharacterizationFactAttribute.HardwareOptInEnvironmentVariable] = "1"
        };

        var attribute = new VcpCharacterizationFactAttribute(
            isWindows: true,
            name => variables.GetValueOrDefault(name));

        Assert.Contains(VcpCharacterizationSafety.SerialEnvironmentVariable, attribute.Skip);
        Assert.Contains(VcpCharacterizationSafety.SettingEnvironmentVariable, attribute.Skip);
        Assert.Contains(VcpCharacterizationSafety.AlternateEnvironmentVariable, attribute.Skip);
    }

    [Fact]
    public void CharacterizationFactRunsOnlyWhenOptInAndArgumentsArePresent()
    {
        var variables = ValidVariables();
        variables[VcpCharacterizationFactAttribute.HardwareOptInEnvironmentVariable] = "1";

        var attribute = new VcpCharacterizationFactAttribute(
            isWindows: true,
            name => variables.GetValueOrDefault(name));

        Assert.Null(attribute.Skip);
    }

    [Fact]
    public void SettleBudgetUsesTheRequiredHeadroomAndHundredMillisecondCeiling()
    {
        Assert.Equal(300, VcpCharacterizationSafety.CalculateSettleBudget(0));
        Assert.Equal(300, VcpCharacterizationSafety.CalculateSettleBudget(136));
        Assert.Equal(400, VcpCharacterizationSafety.CalculateSettleBudget(137));
        Assert.Equal(1200, VcpCharacterizationSafety.CalculateSettleBudget(501));
    }

    [Theory]
    [InlineData("power")]
    [InlineData("input-select")]
    [InlineData("brightness")]
    public void RejectsPowerInputAndAlreadyEnabledSettingsBeforeHardwareIsCreated(string setting)
    {
        var variables = ValidVariables();
        variables[VcpCharacterizationSafety.SettingEnvironmentVariable] = setting;

        Assert.Throws<InvalidOperationException>(() =>
            VcpCharacterizationSafety.Parse(name => variables.GetValueOrDefault(name)));
    }

    [Fact]
    public void ParsesOnlyAnExplicitDisabledUserSettingAndAlternate()
    {
        var variables = ValidVariables();

        var request = VcpCharacterizationSafety.Parse(
            name => variables.GetValueOrDefault(name));

        Assert.Equal("SERIAL-1", request.Serial);
        Assert.Equal("contrast", request.Setting.Name);
        Assert.False(request.Setting.WriteEnabled);
        Assert.Equal(VcpSafetyClass.UserSetting, request.Setting.SafetyClass);
        Assert.Equal(40u, request.Alternate);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(101)]
    public void RejectsSameOrOutOfRangeAlternateWithoutWriting(uint alternate)
    {
        var hardware = new CharacterizationHardware();
        var request = new VcpCharacterizationRequest(
            "SERIAL-1",
            VcpSettingCatalog.Require("contrast"),
            alternate);

        Assert.Throws<InvalidOperationException>(() =>
            VcpCharacterizationSafety.Characterize(hardware, request, _ => { }));

        Assert.Empty(hardware.Writes);
    }

    [Fact]
    public void RunsThreeWriteReadRestoreCyclesAndRestoresAgainInFinally()
    {
        var hardware = new CharacterizationHardware();
        var messages = new List<string>();
        var request = new VcpCharacterizationRequest(
            "SERIAL-1",
            VcpSettingCatalog.Require("contrast"),
            40);

        var result = VcpCharacterizationSafety.Characterize(hardware, request, messages.Add);

        Assert.Equal(50u, result.Original);
        Assert.Equal(100u, result.Maximum);
        Assert.Equal(40u, result.Alternate);
        Assert.Equal(3, result.Cycles.Count);
        Assert.All(result.Cycles, cycle =>
        {
            Assert.True(cycle.AlternateVerified);
            Assert.True(cycle.RestorationVerified);
        });
        Assert.Equal([40u, 50u, 40u, 50u, 40u, 50u, 50u], hardware.Writes);
        Assert.Equal(50u, hardware.Current);
        Assert.True(result.FinalRestorationVerified);
        Assert.True(result.SettleBudgetMilliseconds >= 300);
        Assert.DoesNotContain(messages, message =>
            message.Contains("MANUAL RECOVERY REQUIRED", StringComparison.Ordinal));
    }

    [Fact]
    public void FinallyWarnsWhenRestorationCannotBeVerified()
    {
        var hardware = new CharacterizationHardware(failAfterFirstWrite: true);
        var messages = new List<string>();
        var request = new VcpCharacterizationRequest(
            "SERIAL-1",
            VcpSettingCatalog.Require("contrast"),
            40);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            VcpCharacterizationSafety.Characterize(hardware, request, messages.Add));

        Assert.Contains("alternate", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([40u, 50u, 50u, 50u], hardware.Writes);
        Assert.Contains(messages, message =>
            message.Contains("MANUAL RECOVERY REQUIRED", StringComparison.Ordinal));
    }

    private static Dictionary<string, string> ValidVariables() => new()
    {
        [VcpCharacterizationSafety.SerialEnvironmentVariable] = "SERIAL-1",
        [VcpCharacterizationSafety.SettingEnvironmentVariable] = "contrast",
        [VcpCharacterizationSafety.AlternateEnvironmentVariable] = "40"
    };

    private sealed class CharacterizationHardware(bool failAfterFirstWrite = false)
        : IMonitorHardware
    {
        private bool _unreadable;

        public uint Current { get; private set; } = 50;
        public List<uint> Writes { get; } = [];

        public IReadOnlyList<DiscoveredMonitor> Enumerate() =>
        [
            new(
                new MonitorIdentity("SERIAL-1", "Test Panel", 1),
                @"\\.\DISPLAY1",
                "Test Panel",
                "test",
                null,
                true)
        ];

        public VcpReading Read(MonitorRef monitor, byte code) =>
            _unreadable
                ? new VcpReading(code, false, 0, 0)
                : new VcpReading(code, true, Current, 100);

        public IReadOnlyList<VcpReading> ReadMany(
            MonitorRef monitor,
            IReadOnlyList<byte> codes) =>
            codes.Select(code => Read(monitor, code)).ToArray();

        public bool Write(MonitorRef monitor, byte code, uint value)
        {
            Writes.Add(value);
            if (failAfterFirstWrite)
            {
                _unreadable = true;
                return false;
            }

            Current = value;
            return true;
        }

        public InputCaps GetSupportedInputs(MonitorRef monitor) =>
            throw new NotSupportedException();

        public string? GetCapabilitiesString(MonitorRef monitor) =>
            throw new NotSupportedException();
    }
}

[Collection("DDC/CI hardware")]
public sealed class VcpCharacterizationTests(ITestOutputHelper output)
{
    [VcpCharacterizationFact]
    public void CharacterizesTheExplicitlyApprovedUserSetting()
    {
        // Parse and validate every command-specific safety argument before the real hardware
        // implementation is constructed. This test never edits VcpSettingCatalog.
        var request = VcpCharacterizationSafety.Parse(Environment.GetEnvironmentVariable);
        if (!HardwareLock.TryAcquire(TimeSpan.FromSeconds(5), out var hardwareLock))
            throw new InvalidOperationException(
                "Another ddcmux process owns the DDC/CI hardware lock; characterization was not started.");

        using (hardwareLock)
        {
            var result = VcpCharacterizationSafety.Characterize(
                new Win32MonitorHardware(),
                request,
                output.WriteLine);

            output.WriteLine(
                $"monitorModel={result.MonitorModel} serial={result.RedactedSerial} " +
                $"setting={request.Setting.Name} code=0x{request.Setting.Code:X2}");
            output.WriteLine(
                $"original={result.Original} maximum={result.Maximum} " +
                $"alternate={result.Alternate} settleBudgetMs={result.SettleBudgetMilliseconds}");

            Assert.Equal(3, result.Cycles.Count);
            Assert.All(result.Cycles, cycle => Assert.True(cycle.RestorationVerified));
            Assert.True(result.FinalRestorationVerified);
        }
    }
}

internal sealed record VcpCharacterizationRequest(
    string Serial,
    VcpSettingDefinition Setting,
    uint Alternate);

internal sealed record VcpCharacterizationCycle(
    int Number,
    double AlternateMilliseconds,
    bool AlternateVerified,
    double RestorationMilliseconds,
    bool RestorationVerified);

internal sealed record VcpCharacterizationResult(
    string MonitorModel,
    string RedactedSerial,
    uint Original,
    uint Maximum,
    uint Alternate,
    IReadOnlyList<VcpCharacterizationCycle> Cycles,
    bool FinalRestorationVerified,
    int SettleBudgetMilliseconds);

internal static class VcpCharacterizationSafety
{
    private const int CycleCount = 3;
    private const int FinalRestoreAttempts = 3;
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromSeconds(5);

    public const string SerialEnvironmentVariable = "DDCMUX_VCP_CHARACTERIZATION_SERIAL";
    public const string SettingEnvironmentVariable = "DDCMUX_VCP_CHARACTERIZATION_SETTING";
    public const string AlternateEnvironmentVariable = "DDCMUX_VCP_CHARACTERIZATION_ALTERNATE";

    public static VcpCharacterizationRequest Parse(Func<string, string?> readEnvironmentVariable)
    {
        var serial = RequireArgument(readEnvironmentVariable, SerialEnvironmentVariable);
        var settingName = RequireArgument(readEnvironmentVariable, SettingEnvironmentVariable);
        var alternateText = RequireArgument(readEnvironmentVariable, AlternateEnvironmentVariable);

        VcpSettingDefinition setting;
        try
        {
            setting = VcpSettingCatalog.Require(settingName);
        }
        catch (ConfigException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }

        if (setting.SafetyClass is VcpSafetyClass.Power or VcpSafetyClass.InputSelection)
            throw new InvalidOperationException(
                $"Setting '{setting.Name}' is not permitted in the VCP characterization harness.");

        if (setting.WriteEnabled)
            throw new InvalidOperationException(
                $"Setting '{setting.Name}' is already write-enabled and must not be characterized again.");

        if (!uint.TryParse(
                alternateText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var alternate))
        {
            throw new InvalidOperationException(
                $"{AlternateEnvironmentVariable} must be an explicitly supplied unsigned decimal value.");
        }

        return new VcpCharacterizationRequest(serial, setting, alternate);
    }

    public static int CalculateSettleBudget(double worstMilliseconds)
    {
        if (!double.IsFinite(worstMilliseconds) || worstMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(worstMilliseconds));

        var withHeadroom = Math.Max(300d, 2.2d * worstMilliseconds);
        return checked((int)(Math.Ceiling(withHeadroom / 100d) * 100d));
    }

    public static VcpCharacterizationResult Characterize(
        IMonitorHardware hardware,
        VcpCharacterizationRequest request,
        Action<string> writeOutput)
    {
        var selectedMonitor = Resolve(hardware, request.Serial);
        var original = hardware.Read(selectedMonitor.Ref, request.Setting.Code);
        if (!original.Ok)
            throw new InvalidOperationException(
                $"VCP 0x{request.Setting.Code:X2} was not readable on the selected monitor.");
        if (request.Alternate == original.Current)
            throw new InvalidOperationException(
                $"The explicit alternate for '{request.Setting.Name}' must differ from the original value.");

        if (original.Maximum > 0 && request.Alternate > original.Maximum)
            throw new InvalidOperationException(
                $"The explicit alternate {request.Alternate} exceeds the panel maximum {original.Maximum}.");

        writeOutput(
            $"monitorModel={selectedMonitor.Identity.Model} serial={Redact(request.Serial)} " +
            $"original current={original.Current} maximum={original.Maximum} " +
            $"alternate={request.Alternate}");

        var cycles = new List<VcpCharacterizationCycle>(CycleCount);
        ExceptionDispatchInfo? characterizationFailure = null;
        var finalRestorationVerified = false;
        Exception? finalRestorationFailure = null;

        try
        {
            for (var cycle = 1; cycle <= CycleCount; cycle++)
            {
                var alternateMilliseconds = WriteAndVerify(
                    hardware,
                    request,
                    request.Alternate,
                    "alternate");
                writeOutput(
                    $"cycle={cycle} alternate={request.Alternate} " +
                    $"verified=true elapsedMs={alternateMilliseconds:F1}");

                var restoration = TryRestore(
                    hardware,
                    request,
                    original.Current,
                    maxAttempts: 1);
                writeOutput(
                    $"cycle={cycle} restore={original.Current} " +
                    $"verified={restoration.Verified.ToString().ToLowerInvariant()} " +
                    $"elapsedMs={restoration.ElapsedMilliseconds:F1}");

                cycles.Add(new VcpCharacterizationCycle(
                    cycle,
                    alternateMilliseconds,
                    AlternateVerified: true,
                    restoration.ElapsedMilliseconds,
                    restoration.Verified));

                if (!restoration.Verified)
                    throw new InvalidOperationException(
                        $"Cycle {cycle} did not verify restoration to {original.Current}.",
                        restoration.Failure);
            }
        }
        catch (Exception exception)
        {
            characterizationFailure = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            var restoration = TryRestore(
                hardware,
                request,
                original.Current,
                FinalRestoreAttempts);
            finalRestorationVerified = restoration.Verified;
            finalRestorationFailure = restoration.Failure;
            writeOutput(
                $"finally restore={original.Current} " +
                $"verified={restoration.Verified.ToString().ToLowerInvariant()} " +
                $"elapsedMs={restoration.ElapsedMilliseconds:F1}");

            if (!restoration.Verified)
            {
                writeOutput(
                    "MANUAL RECOVERY REQUIRED: restoration could not be verified. " +
                    $"Set VCP 0x{request.Setting.Code:X2} on serial {Redact(request.Serial)} " +
                    $"back to {original.Current} before further testing.");
            }
        }

        if (characterizationFailure is not null)
        {
            if (!finalRestorationVerified)
                characterizationFailure.SourceException.Data["VcpRestorationFailure"] =
                    finalRestorationFailure ?? new InvalidOperationException(
                        $"Failed to verify restoration to {original.Current}.");
            characterizationFailure.Throw();
        }

        if (!finalRestorationVerified)
            throw new InvalidOperationException(
                $"Failed to verify final restoration to {original.Current}.",
                finalRestorationFailure);

        var worstMilliseconds = cycles
            .SelectMany(cycle => new[]
            {
                cycle.AlternateMilliseconds,
                cycle.RestorationMilliseconds
            })
            .Max();

        return new VcpCharacterizationResult(
            selectedMonitor.Identity.Model,
            Redact(request.Serial),
            original.Current,
            original.Maximum,
            request.Alternate,
            cycles,
            finalRestorationVerified,
            CalculateSettleBudget(worstMilliseconds));
    }

    private static string RequireArgument(
        Func<string, string?> readEnvironmentVariable,
        string name)
    {
        var value = readEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{name} must be supplied explicitly.");

        return value.Trim();
    }

    private static double WriteAndVerify(
        IMonitorHardware hardware,
        VcpCharacterizationRequest request,
        uint target,
        string purpose)
    {
        var stopwatch = Stopwatch.StartNew();
        if (!hardware.Write(Resolve(hardware, request.Serial).Ref, request.Setting.Code, target))
            throw new InvalidOperationException(
                $"The monitor did not acknowledge the {purpose} write to {target}.");

        if (!WaitForValue(hardware, request, target, stopwatch))
            throw new InvalidOperationException(
                $"The {purpose} value {target} was not observed within " +
                $"{VerificationTimeout.TotalSeconds:F0} seconds.");

        return stopwatch.Elapsed.TotalMilliseconds;
    }

    private static (bool Verified, double ElapsedMilliseconds, Exception? Failure) TryRestore(
        IMonitorHardware hardware,
        VcpCharacterizationRequest request,
        uint original,
        int maxAttempts)
    {
        var stopwatch = Stopwatch.StartNew();
        Exception? lastFailure = null;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                var acknowledged = hardware.Write(
                    Resolve(hardware, request.Serial).Ref,
                    request.Setting.Code,
                    original);
                var reading = hardware.Read(
                    Resolve(hardware, request.Serial).Ref,
                    request.Setting.Code);
                if (reading.Ok && reading.Current == original)
                    return (true, stopwatch.Elapsed.TotalMilliseconds, null);

                if (acknowledged && WaitForValue(hardware, request, original, stopwatch))
                    return (true, stopwatch.Elapsed.TotalMilliseconds, null);

                lastFailure = new InvalidOperationException(
                    $"Restoration attempt {attempt + 1} was not verified.");
            }
            catch (Exception exception)
            {
                lastFailure = exception;
            }
        }

        return (false, stopwatch.Elapsed.TotalMilliseconds, lastFailure);
    }

    private static bool WaitForValue(
        IMonitorHardware hardware,
        VcpCharacterizationRequest request,
        uint expected,
        Stopwatch stopwatch)
    {
        while (stopwatch.Elapsed < VerificationTimeout)
        {
            var reading = hardware.Read(
                Resolve(hardware, request.Serial).Ref,
                request.Setting.Code);
            if (reading.Ok && reading.Current == expected)
                return true;

            Thread.Sleep(20);
        }

        return false;
    }

    private static DiscoveredMonitor Resolve(IMonitorHardware hardware, string serial)
    {
        var matches = hardware.Enumerate()
            .Where(monitor => string.Equals(
                monitor.Identity.EdidSerial,
                serial,
                StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();

        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException(
                $"No active monitor matches serial {Redact(serial)}."),
            _ => throw new InvalidOperationException(
                $"Multiple active monitors match serial {Redact(serial)}.")
        };
    }

    private static string Redact(string serial)
    {
        if (serial.Length <= 4)
            return new string('*', serial.Length);

        return $"***{serial[^4..]}";
    }
}
