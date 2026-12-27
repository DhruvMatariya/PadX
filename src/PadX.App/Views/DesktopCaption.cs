using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PadX.App.Views;

internal static class DesktopCaption
{
    private const int UseImmersiveDarkMode = 20;

    public static void UseDarkCaption(object? sender, EventArgs e)
    {
        if (sender is not Window window || SystemParameters.HighContrast)
            return;

        int enabled = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, UseImmersiveDarkMode, in enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
