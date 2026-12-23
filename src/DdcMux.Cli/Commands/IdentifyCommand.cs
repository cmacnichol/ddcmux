using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware;
using DdcMux.Hardware.Win32;

namespace DdcMux.Cli;

internal static class IdentifyCommand
{
    private const int DefaultSeconds = 3;
    private const int HardwareLockTimeoutSeconds = 5;
    private const string Usage = """
        Usage:
          ddcmux identify <monitor|--all> [--seconds <1-30>]
        """;

    internal static int Run(ParsedArgs args, TextWriter stdout, TextWriter stderr, Func<CommandContext> createContext)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancel;
        try
        {
            return Run(args, stdout, stderr, createContext, CreateStandaloneIdentifier,
                new BlockingDelay(), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return WriteError(args, stdout, stderr, "Identification cancelled.", ExitCode.Partial);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    internal static int Run(
        ParsedArgs args,
        TextWriter stdout,
        TextWriter stderr,
        Func<CommandContext> createContext,
        Func<IMonitorHardware, IMonitorIdentifier> createIdentifier,
        IIdentificationDelay delay,
        CancellationToken cancellationToken)
    {
        if (!TryParse(args, out var target, out var durationSeconds, out var error))
            return WriteError(args, stdout, stderr, error!, ExitCode.ConfigError);

        var context = createContext();
        var results = new IdentificationService(context.Hardware, createIdentifier(context.Hardware), delay).Identify(
            context.Config, target, args.All, durationSeconds, cancellationToken);

        if (args.Json)
        {
            JsonReporter.WriteIdentify(new JsonIdentifyResponse(
                Reporter.ExitCodeFor(results) == ExitCode.Partial,
                results.Select(result => new JsonIdentificationRow(
                    result.Alias,
                    result.EdidSerial,
                    result.Model,
                    result.Method.ToString(),
                    result.DurationSeconds,
                    result.Outcome,
                    result.Detail)).ToArray()), stdout);
        }
        else
        {
            Reporter.WriteIdentification(stdout, results);
        }

        return (int)Reporter.ExitCodeFor(results);
    }

    private static bool TryParse(
        ParsedArgs args,
        out string? target,
        out int durationSeconds,
        out string? error)
    {
        target = null;
        durationSeconds = args.Seconds ?? DefaultSeconds;
        error = null;

        if (args.Verify || args.NoVerify)
        {
            error = "Identify does not accept --verify or --no-verify.";
            return false;
        }

        if (args.IncludeInput || (args.All ? args.Operands.Length != 0 : args.Operands.Length != 1))
        {
            error = Usage;
            return false;
        }

        if (durationSeconds is < 1 or > 30)
        {
            error = "Identification duration must be between 1 and 30 seconds.";
            return false;
        }

        target = args.All ? null : args.Operands[0];
        return true;
    }

    internal static IMonitorIdentifier CreateStandaloneIdentifier(IMonitorHardware hardware) =>
        CreateStandaloneIdentifier(hardware, Overlay.Show);

    internal static IMonitorIdentifier CreateStandaloneIdentifier(
        IMonitorHardware hardware,
        Func<ScreenBounds, uint, IDisposable?> showOverlay) =>
        new Win32Identifier(
            hardware,
            new HardwareLockedIdentifier(
                new BrightnessFlashIdentifier(hardware),
                TimeSpan.FromSeconds(HardwareLockTimeoutSeconds)),
            showOverlay);

    private static int WriteError(
        ParsedArgs args, TextWriter stdout, TextWriter stderr, string error, ExitCode exit)
    {
        stderr.WriteLine($"error: {error}");
        if (args.Json)
            JsonReporter.WriteError(new JsonErrorResponse(error, (int)exit), stdout);
        return (int)exit;
    }

    private sealed class BlockingDelay : IIdentificationDelay
    {
        public void Wait(TimeSpan duration, CancellationToken cancellationToken)
        {
            cancellationToken.WaitHandle.WaitOne(duration);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
