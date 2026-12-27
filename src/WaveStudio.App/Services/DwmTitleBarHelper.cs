using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WaveStudio.App.Services;

public static class DwmTitleBarHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    public static void ApplyTitleBarTheme(Window? window, bool useDarkMode)
    {
        if (window is null)
        {
            return;
        }

        WindowInteropHelper helper = new(window);
        if (helper.Handle == nint.Zero)
        {
            window.SourceInitialized += OnSourceInitialized;
            return;
        }

        ApplyToHandle(helper.Handle, useDarkMode);

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != nint.Zero)
            {
                ApplyToHandle(hwnd, useDarkMode);
            }
        }
    }

    private static void ApplyToHandle(nint hwnd, bool useDarkMode)
    {
        int enabled = useDarkMode ? 1 : 0;
        int hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
        if (hr != 0)
        {
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
        }
    }
}
