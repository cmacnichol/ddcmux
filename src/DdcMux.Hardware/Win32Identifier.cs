using DdcMux.Core;
using DdcMux.Core.Setup;
using DdcMux.Hardware.Win32;

namespace DdcMux.Hardware;

/// <summary>
/// Production monitor identification: a full-screen coloured panel on the monitor in question.
///
/// Falls back to the DDC brightness flash for a monitor with no desktop bounds - one Windows is not
/// currently showing anything on - because there is no rectangle to cover (spec section 8).
/// </summary>
public sealed class Win32Identifier : IMonitorIdentifier
{
    /// <summary>COLORREF is 0x00BBGGRR, so this is orange.</summary>
    private const uint Orange = 0x0020A5FF;

    private readonly IMonitorHardware _hardware;
    private readonly IMonitorIdentifier _fallback;
    private readonly Func<ScreenBounds, uint, IDisposable?> _showOverlay;

    public Win32Identifier(IMonitorHardware hardware, bool allowBrightnessFallback = true)
        : this(
            hardware,
            allowBrightnessFallback
                ? new BrightnessFlashIdentifier(hardware)
                : NullIdentifier.Instance,
            Overlay.Show)
    {
    }

    public Win32Identifier(
        IMonitorHardware hardware,
        IMonitorIdentifier fallback,
        Func<ScreenBounds, uint, IDisposable?> showOverlay)
    {
        _hardware = hardware;
        _fallback = fallback;
        _showOverlay = showOverlay;
    }

    internal Win32Identifier(
        IMonitorHardware hardware,
        bool allowBrightnessFallback,
        Func<ScreenBounds, uint, IDisposable?> showOverlay)
        : this(
            hardware,
            allowBrightnessFallback
                ? new BrightnessFlashIdentifier(hardware)
                : NullIdentifier.Instance,
            showOverlay)
    {
    }

    public IDisposable Identify(SetupMonitor monitor, int ordinal, int total)
    {
        if (!FreshMonitorLocator.TryResolveMonitor(
                _hardware,
                monitor.Identity,
                out var fresh))
        {
            return Unavailable(monitor, ordinal, total);
        }

        var current = monitor with
        {
            Identity = fresh.Identity,
            GdiName = fresh.GdiName,
            Bounds = fresh.Bounds,
            Primary = fresh.Primary
        };

        if (current.Bounds is { } bounds)
        {
            var overlay = _showOverlay(bounds, Orange);
            if (overlay is not null)
                return new IdentificationSession(overlay, IdentificationMethod.Overlay, active: true);
        }

        var fallback = _fallback.Identify(current, ordinal, total);
        return fallback is IIdentificationStatus { IsActive: true }
            ? new IdentificationSession(fallback, IdentificationMethod.BrightnessFallback, active: true)
            : new IdentificationSession(fallback, IdentificationMethod.Unavailable, active: false);
    }

    private static IDisposable Unavailable(SetupMonitor monitor, int ordinal, int total) =>
        new IdentificationSession(
            NullIdentifier.Instance.Identify(monitor, ordinal, total),
            IdentificationMethod.Unavailable,
            active: false);

    private sealed class IdentificationSession(
        IDisposable inner,
        IdentificationMethod method,
        bool active)
        : IDisposable, IIdentificationStatus, IIdentificationDetails
    {
        private bool _disposed;

        public IdentificationMethod Method => method;
        public string? Detail => null;

        public bool IsActive =>
            !_disposed &&
            active &&
            (inner is not IIdentificationStatus status || status.IsActive);

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            inner.Dispose();
        }
    }
}
