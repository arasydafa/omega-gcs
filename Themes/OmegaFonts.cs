using System.IO;
using System.Windows.Media;

namespace Omega_Ground_Control_Station;

/// <summary>
/// Font family sources for the bundled OFL fonts (Assets/Fonts, copied next to the exe).
///
/// WPF resolves a *relative* FontFamily source such as <c>./Assets/Fonts/#Plus Jakarta Sans</c>
/// against the XAML base URI, not the output folder, and silently falls back to Arial when
/// that location misses - so the path is computed from the assembly location instead and
/// injected into the theme with <c>{x:Static}</c> while App.xaml is still being parsed.
/// </summary>
public static class OmegaFonts
{
    /// <summary>Plus Jakarta Sans - every UI label, value and button.</summary>
    public static FontFamily Ui { get; } = new(Source("Plus Jakarta Sans"));

    /// <summary>JetBrains Mono - telemetry values, terminal-style lines, paths.</summary>
    public static FontFamily Mono { get; } = new(Source("JetBrains Mono"));

    private static string Source(string family)
        => Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts") + $"\\#{family}";
}
