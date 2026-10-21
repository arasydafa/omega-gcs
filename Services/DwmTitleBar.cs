using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Paints the non-client caption with the active theme. Windows 10 only understands
/// immersive dark mode; Windows 11 also accepts explicit caption/text/border colors.
/// Every call is best effort: an unsupported attribute leaves the system chrome alone.
/// </summary>
internal static class DwmTitleBar
{
    private const int BorderColor = 34;
    private const int CaptionColor = 35;
    private const int TextColor = 36;
    private const int ImmersiveDarkMode = 20;
    private const int ImmersiveDarkModeLegacy = 19;

    public static void Apply(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var mode = dark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref mode, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, ImmersiveDarkModeLegacy, ref mode, sizeof(int));

        // Caption attrs 35/36 exist on Windows 11 22000+; older builds reject them,
        // leaving the immersive flag above in charge of the caption.
        SetColor(window, handle, CaptionColor, "Brush.Surface");
        SetColor(window, handle, TextColor, "Brush.Text");
        SetColor(window, handle, BorderColor, "Brush.Border");
    }

    private static void SetColor(Window window, IntPtr handle, int attribute, string resourceKey)
    {
        if (window.TryFindResource(resourceKey) is not SolidColorBrush brush)
            return;

        var color = brush.Color;
        var value = color.R | (color.G << 8) | (color.B << 16); // COLORREF, not ARGB
        DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
