namespace Oomfi.Prefs;

/// <summary>
/// oomfi-flavored theme preferences. Extends the generic vibekit theme
/// with node-editor-specific highlight modes and a brightness/accent
/// customization surface that the Appearance tab exposes.
///
/// Port of Python <c>oomfi.prefs.theme_prefs.OmfiThemePrefs</c> — mutable
/// dataclass that satisfies the <c>IThemePrefs</c> protocol via duck-typed
/// fields (mode, follow_system_theme, brightness, accent, accent_bg, …).
///
/// TODO[integration]: the actual vibekit <c>IThemePrefs</c> protocol
/// specifies more palette fields (BG_CHILD, BG_FRAME, ACCENT_ACTIVE, …)
/// than we have yet; these mirror the Python shape and will be expanded
/// once <c>Vibekit.Platform.IThemePrefs</c> is finalized.
/// </summary>
public sealed class OmfiThemePrefs : Vibekit.Platform.Storage.Prefs
{
    /// <summary>0 = dark, 1 = light. Matches Python's DARK_MODE / LIGHT_MODE.</summary>
    public int Mode { get; set; }

    public bool  FollowSystemTheme { get; set; }
    public float Brightness        { get; set; } = 1f;

    /// <summary>Primary accent color (red room crimson). RGBA in 0..1.</summary>
    public float[] Accent { get; set; } = [0.80f, 0.16f, 0.16f, 1.00f];

    /// <summary>Accent background tint (dark crimson). RGBA in 0..1.</summary>
    public float[] AccentBg { get; set; } = [0.61f, 0.23f, 0.23f, 1.00f];

    /// <summary>Selected-node ring and marquee source. 0=theme, 1=accent, 2=custom.</summary>
    public int NodeSelectionHighlightMode { get; set; }

    public float[] NodeSelectionHighlightColor { get; set; } = [1f, 1f, 1f, 1f];

    /// <summary>Right-click context target outline. 0=theme, 1=accent, 2=custom.</summary>
    public int NodeContextHighlightMode { get; set; }

    public float[] NodeContextHighlightColor { get; set; } = [1f, 1f, 1f, 1f];

    public static OmfiThemePrefs CreateDefault() => new();

    /// <summary>
    /// Format the current theme prefs as a source-ready C# literal for paste
    /// into default-theme definitions. Port of Python
    /// <c>format_theme_prefs_python</c>; here we emit a C# initializer
    /// instead of Python.
    /// </summary>
    public static string FormatAsCSharp(OmfiThemePrefs p)
    {
        // Minimal faithful rendering — expand as palette grows.
        return $"new OmfiThemePrefs {{ Mode = {p.Mode}, FollowSystemTheme = {p.FollowSystemTheme.ToString().ToLowerInvariant()}, " +
               $"Brightness = {p.Brightness:F2}f, " +
               $"Accent = new float[] {{ {string.Join("f, ", p.Accent.Select(v => v.ToString("F3")))}f }} }}";
    }
}
