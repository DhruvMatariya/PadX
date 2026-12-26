using System.Runtime.InteropServices;
using System.Text;

namespace PadX.Input;

public sealed partial class WindowsForegroundApplication
{
    /// <summary>Samples fullscreen state away from input. Sampling also detects window changes without a focus event.</summary>
    public static async Task WatchFullscreenAsync(Action<bool> changed, CancellationToken cancellationToken)
    {
        bool? last = null;
        using var interval = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        do
        {
            var fullscreen = IsForegroundFullscreen();
            if (last != fullscreen)
            {
                changed(fullscreen);
                last = fullscreen;
            }
        } while (await interval.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private static bool IsForegroundFullscreen()
    {
        if (ReadForeground() is not { } identity)
            return false;
        var window = identity.Window;
        if (window == GetShellWindow() || window == GetDesktopWindow() || IsIconic(window) || !IsWindowVisible(window))
            return false;

        var name = new StringBuilder(64);
        _ = GetClassNameW(window, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        const int StyleIndex = -16;
        const int Caption = 0x00C00000;
        if (IsZoomed(window) && (GetWindowLongW(window, StyleIndex) & Caption) == Caption)
            return false;

        // Compare the DWM visible rectangle and monitor bounds in physical pixels, including mixed-DPI displays.
        var previousContext = SetThreadDpiAwarenessContext(new nint(-4));
        try
        {
            var monitor = MonitorFromWindow(window, 2);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfoW(monitor, ref info))
                return false;
            if (DwmGetWindowAttribute(window, 9, out var bounds, Marshal.SizeOf<Rect>()) != 0 &&
                (previousContext == 0 || !GetWindowRect(window, out bounds)))
                return false;

            const int tolerance = 2;
            var screen = info.Monitor;
            return bounds.Left <= screen.Left + tolerance && bounds.Top <= screen.Top + tolerance &&
                bounds.Right >= screen.Right - tolerance && bounds.Bottom >= screen.Bottom - tolerance &&
                ReadForeground() == identity;
        }
        finally
        {
            if (previousContext != 0)
                SetThreadDpiAwarenessContext(previousContext);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetShellWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out Rect bounds, int size);
}
