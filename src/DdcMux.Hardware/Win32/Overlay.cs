using System.Runtime.InteropServices;
using DdcMux.Core;

namespace DdcMux.Hardware.Win32;

/// <summary>
/// A borderless, click-through, always-on-top coloured panel covering one monitor, used to show
/// the user which physical display the setup wizard is asking about.
///
/// Raw Win32 by requirement: WinForms and WPF are not NativeAOT-friendly here and would work
/// against the project's stable 4–8 MiB NativeAOT size budget and current range.
///
/// Each overlay owns a thread. A window's messages are dispatched on the thread that created it,
/// and the wizard's thread sits in Console.ReadKey - without a dedicated pump the overlay never
/// paints.
/// </summary>
public static class Overlay
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;   // keep it out of Alt-Tab
    private const int WS_EX_NOACTIVATE = 0x08000000;   // never steal focus from the wizard
    private const int WS_EX_TRANSPARENT = 0x00000020;  // clicks pass through

    private const int SW_SHOWNOACTIVATE = 4;
    private const uint LWA_ALPHA = 0x2;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_REMOVE = 0x0001;
    private const uint QS_ALLINPUT = 0x04FF;
    private const uint MWMO_INPUTAVAILABLE = 0x0004;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint INFINITE = uint.MaxValue;
    private const byte Alpha = 200; // out of 255: solid enough to be obvious, not opaque
    private const int StartupTimeoutMilliseconds = 2000;

    private const string ClassName = "DdcMuxIdentifyOverlay";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public IntPtr lpszMenuName, lpszClassName, hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int ptX, ptY;
        public uint lPrivate;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    // MUST be static. A WNDPROC outlives the call that registers it, so a local plus
    // GC.KeepAlive is not enough - the same class of bug MonitorEnum documents.
    private static readonly WndProc Procedure = WindowProcedure;
    private static readonly object ClassGate = new();
    private static readonly SemaphoreSlim OverlaySlot = new(1, 1);
    private static ushort _atom;
    private static IntPtr _background;

    internal static bool FailClosePostForTesting { get; set; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int exStyle, string className, string? windowName, int style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(
        out MSG msg, IntPtr hwnd, uint min, uint max, uint removeMessage);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint MsgWaitForMultipleObjectsEx(
        uint count, [In] IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    /// <summary>Overlays created and not yet closed. Tests assert this returns to zero.</summary>
    public static int OpenCount => Volatile.Read(ref _open);

    private static int _open;

    /// <summary>
    /// Shows a coloured panel over the given desktop rectangle. Returns null - never throws - when
    /// the window cannot be created, for example in a session with no interactive desktop. The
    /// caller falls back to the brightness flash.
    /// </summary>
    public static IDisposable? Show(ScreenBounds bounds, uint colorRef)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;

        var slotOwnedByCaller = false;
        var startupOwnedByCaller = false;
        Startup? startup = null;

        try
        {
            if (!OverlaySlot.Wait(StartupTimeoutMilliseconds)) return null;
            slotOwnedByCaller = true;

            startup = new Startup(bounds, colorRef);
            startupOwnedByCaller = true;
            var thread = new Thread(() =>
            {
                try { OwnWindow(startup); }
                catch { } // Never let an interop or cleanup exception terminate the process.
            })
            { IsBackground = true, Name = "ddcmux-overlay" };

            thread.Start();
            slotOwnedByCaller = false; // The owner thread now releases the single-overlay slot.
            startupOwnedByCaller = false;

            if (!startup.Ready.Task.Wait(StartupTimeoutMilliseconds))
            {
                startup.Ownership.TrySetResult(false);
                return null;
            }

            var window = startup.Ready.Task.GetAwaiter().GetResult();
            if (window == IntPtr.Zero)
            {
                startup.Ownership.TrySetResult(false);
                return null;
            }

            var handle = new Handle(window, startup);
            if (!startup.Ownership.TrySetResult(true))
            {
                handle.Dispose();
                return null;
            }

            return handle;
        }
        catch
        {
            startup?.Ownership.TrySetResult(false);
            return null;
        }
        finally
        {
            if (startupOwnedByCaller) startup?.Dispose();
            if (slotOwnedByCaller) OverlaySlot.Release();
        }
    }

    private static void OwnWindow(Startup startup)
    {
        var window = IntPtr.Zero;
        var counted = false;

        try
        {
            try
            {
                window = Create(startup.Bounds, startup.ColorRef);
                if (window != IntPtr.Zero)
                {
                    Interlocked.Increment(ref _open);
                    counted = true;
                }
            }
            catch
            {
                window = IntPtr.Zero;
            }
            finally
            {
                // Publish only after OpenCount is visible, so Show cannot return a handle early.
                startup.Ready.TrySetResult(window);
            }

            bool accepted;
            try { accepted = startup.Ownership.Task.GetAwaiter().GetResult(); }
            catch { accepted = false; }

            // A timed-out caller owns no IDisposable. Destroy any window that appeared after its
            // timeout on this, the creating thread, rather than leaving an orphan.
            if (window == IntPtr.Zero || !accepted) return;

            PumpMessages(startup);
        }
        catch
        {
            // The public API is best effort; Win32 failures fall back to the brightness flash.
        }
        finally
        {
            if (window != IntPtr.Zero)
            {
                try { DestroyWindow(window); }
                catch { }
            }

            if (counted) Interlocked.Decrement(ref _open);

            try { startup.Dispose(); }
            catch { }

            try { OverlaySlot.Release(); }
            catch { }
        }
    }

    private static void PumpMessages(Startup startup)
    {
        while (true)
        {
            var wait = MsgWaitForMultipleObjectsEx(
                1, startup.CloseWaitHandles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);

            // A failed WM_CLOSE post signals this event. It is not backed by the message queue,
            // so it remains deliverable even when that queue has reached its quota.
            if (wait == WAIT_OBJECT_0) return;
            if (wait != WAIT_OBJECT_0 + 1) return;

            while (PeekMessageW(out var message, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (message.message == WM_QUIT) return;
                DispatchMessageW(ref message);
            }
        }
    }

    private static IntPtr Create(ScreenBounds bounds, uint colorRef)
    {
        var window = IntPtr.Zero;

        try
        {
            if (!EnsureClass(colorRef)) return IntPtr.Zero;

            window = CreateWindowExW(
                WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
                    WS_EX_TRANSPARENT,
                ClassName, null, WS_POPUP,
                bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);

            if (window == IntPtr.Zero) return IntPtr.Zero;
            if (!SetLayeredWindowAttributes(window, 0, Alpha, LWA_ALPHA))
            {
                DestroyWindow(window);
                return IntPtr.Zero;
            }

            ShowWindow(window, SW_SHOWNOACTIVATE);
            return window;
        }
        catch
        {
            if (window != IntPtr.Zero)
            {
                try { DestroyWindow(window); }
                catch { }
            }

            return IntPtr.Zero;
        }
    }

    /// <summary>Registers the window class once per process; a second attempt fails.</summary>
    private static bool EnsureClass(uint colorRef)
    {
        lock (ClassGate)
        {
            if (_atom != 0) return _background != IntPtr.Zero;

            var brush = IntPtr.Zero;
            var className = IntPtr.Zero;

            try
            {
                brush = CreateSolidBrush(colorRef);
                if (brush == IntPtr.Zero) return false;

                className = Marshal.StringToHGlobalUni(ClassName);
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                    hInstance = GetModuleHandleW(null),
                    hbrBackground = brush,
                    lpszClassName = className
                };

                var atom = RegisterClassExW(ref wc);
                if (atom == 0) return false;

                _background = brush;
                _atom = atom;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (className != IntPtr.Zero) Marshal.FreeHGlobal(className);
                if (_atom == 0 && brush != IntPtr.Zero)
                {
                    try { DeleteObject(brush); }
                    catch { }
                }
            }
        }
    }

    private static IntPtr WindowProcedure(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }

            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private sealed class Startup : IDisposable
    {
        private readonly EventWaitHandle _closeFallback =
            new(false, EventResetMode.ManualReset);

        public Startup(ScreenBounds bounds, uint colorRef)
        {
            Bounds = bounds;
            ColorRef = colorRef;
            CloseWaitHandles = [_closeFallback.SafeWaitHandle.DangerousGetHandle()];
        }

        public ScreenBounds Bounds { get; }
        public uint ColorRef { get; }
        public IntPtr[] CloseWaitHandles { get; }
        public TaskCompletionSource<IntPtr> Ready { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Ownership { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SignalCloseFallback()
        {
            try { _closeFallback.Set(); }
            catch { }
        }

        public void Dispose() => _closeFallback.Dispose();
    }

    private sealed class Handle(IntPtr window, Startup startup) : IDisposable
    {
        private int _closed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;

            // Ask the owning thread to close it. Destroying a window from another thread is not
            // allowed, so post rather than call DestroyWindow here.
            var posted = false;
            try
            {
                posted = !FailClosePostForTesting &&
                    PostMessageW(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }

            if (!posted) startup.SignalCloseFallback();
        }
    }
}
