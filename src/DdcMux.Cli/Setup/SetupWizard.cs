using DdcMux.Core;
using DdcMux.Core.Setup;

namespace DdcMux.Cli.Setup;

/// <summary>
/// The guided discovery loop. Deliberately thin: every decision already lives in SetupModel, the
/// probe and the identifier. This gathers facts, drives the loop, and translates rejections into
/// messages.
/// </summary>
public static class SetupWizard
{
    /// <summary>
    /// Hold long enough to cross the measured ~10 second dead-input auto-return, so the probe can
    /// distinguish a live source from firmware scanning and restoring the prior input.
    /// </summary>
    public static TimeSpan ProbeHold { get; } = TimeSpan.FromSeconds(12);

    /// <summary>
    /// Reads every fact the walk needs, once. The capabilities string costs seconds per monitor, so
    /// this is the only place it is fetched and nothing re-reads it later.
    ///
    /// Writes nothing.
    /// </summary>
    public static IReadOnlyList<SetupMonitor> Gather(IMonitorHardware hardware)
    {
        var gathered = new List<SetupMonitor>();

        foreach (var monitor in hardware.Enumerate())
        {
            var readingReference = ResolveFact(
                hardware, monitor.Identity, "current input");
            var reading = hardware.Read(readingReference.Ref, VcpCode.InputSelect);

            var capabilitiesReference = ResolveFact(
                hardware, monitor.Identity, "capabilities");
            var capabilities = hardware.GetCapabilitiesString(capabilitiesReference.Ref);
            var discovered = InputDiscovery.Resolve(capabilities, reading);

            var placement = ResolveFact(hardware, monitor.Identity, "desktop placement");
            gathered.Add(new SetupMonitor(
                placement.Identity,
                placement.GdiName,
                placement.Bounds,
                placement.Primary,
                discovered.Values,
                reading.Ok ? reading.Current : null,
                discovered.Evidence));
        }

        return gathered;
    }

    private static DiscoveredMonitor ResolveFact(
        IMonitorHardware hardware,
        MonitorIdentity identity,
        string fact)
    {
        if (FreshMonitorLocator.TryResolveMonitor(hardware, identity, out var monitor))
            return monitor;

        throw new SetupException(
            $"Monitor serial '{identity.EdidSerial}' is no longer connected uniquely while " +
            $"reading its {fact}. Setup stopped without writing anything.");
    }

    /// <summary>Returns true when the user finished and asked to save.</summary>
    public static bool Run(
        SetupModel model,
        IWizardIo io,
        IMonitorIdentifier identifier,
        InputProbe probe)
    {
        IDisposable? identified = null;
        var identifiedIndex = -1;

        try
        {
            while (true)
            {
                // Re-identify whenever the current monitor changes, including on Back.
                if (model.Index != identifiedIndex)
                {
                    var previous = identified;
                    identified = null;
                    Release(previous, io);
                    identifiedIndex = model.Index;

                    if (!model.Complete)
                        identified = Identify(model, io, identifier);
                }

                io.SetIdentificationActive(
                    identified is IIdentificationStatus { IsActive: true });
                var action = io.Next(model);

                switch (action)
                {
                    case WizardAction.Cancel:
                        return false;

                    case WizardAction.Save:
                        if (!model.Complete)
                        {
                            io.Report(
                                "Finish the walk before saving. Some monitors are unanswered.");
                            continue;
                        }

                        return true;

                    case WizardAction.Apply apply:
                        try
                        {
                            model.Apply(apply.Command);
                        }
                        catch (SetupException exception)
                        {
                            io.Report(exception.Message);
                        }

                        continue;

                    case WizardAction.AddInput input:
                        try
                        {
                            model.AddInput(input.Value);
                        }
                        catch (SetupException exception)
                        {
                            io.Report(exception.Message);
                        }

                        continue;

                    case WizardAction.ProbeInput input:
                        // Input switching can rebuild Windows display topology. The old marker's
                        // bounds and HWND are therefore invalid even when the same panel remains.
                        var markerBeforeProbe = identified;
                        identified = null;
                        Release(markerBeforeProbe, io);
                        identifiedIndex = -1;
                        RunProbe(model, io, probe, input.Value);
                        continue;

                    case WizardAction.None:
                        continue;

                    default:
                        io.Report($"Unsupported action '{action.GetType().Name}'.");
                        continue;
                }
            }
        }
        finally
        {
            Release(identified, io);
        }
    }

    /// <summary>
    /// Identification only helps the user recognise a panel. If its brightness cannot be confirmed
    /// as restored, say so and keep going: stopping would also throw away every answer so far.
    /// </summary>
    private static IDisposable? Identify(
        SetupModel model,
        IWizardIo io,
        IMonitorIdentifier identifier)
    {
        try
        {
            return identifier.Identify(model.Current, model.Index + 1, model.Monitors.Count);
        }
        catch (BrightnessRestoreException exception)
        {
            io.Report(exception.Message);
            return null;
        }
    }

    private static void Release(IDisposable? identified, IWizardIo io)
    {
        try
        {
            identified?.Dispose();
        }
        catch (BrightnessRestoreException exception)
        {
            io.Report(exception.Message);
        }
    }

    private static void RunProbe(SetupModel model, IWizardIo io, InputProbe probe, uint value)
    {
        if (model.Complete)
        {
            io.Report("There is no monitor to probe. Go back to one first.");
            return;
        }

        ProbeResult result;
        try
        {
            result = probe.Probe(model.Current, value, ProbeHold);
        }
        catch (SetupException exception)
        {
            io.Report(exception.Message);
            return;
        }

        io.ReportProbe(result);
    }
}
