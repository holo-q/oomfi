namespace Oomfi;

/// <summary>
/// Own the live theme runtime lane for oomfi.
///
/// Theme application, persistence, quick mode toggles, and chrome-facing
/// mode presentation are one runtime seam. These verbs should not live on
/// the menu actor just because a menu entry or rail button happens to
/// trigger them.
///
/// Port of Python <c>oomfi.prefs.oomfi_theme.OmfiTheme</c>.
/// </summary>
public sealed class OmfiTheme
{
    private const int DarkMode  = 0;
    private const int LightMode = 1;

    private readonly PrefsRegistry _prefs;
    private readonly Func<object?> _getRenderer;

    public OmfiTheme(PrefsRegistry prefs, Func<object?> getRenderer)
    {
        _prefs = prefs;
        _getRenderer = getRenderer;
    }

    private OmfiThemePrefs ThemePrefs() => _prefs.Get<OmfiThemePrefs>();

    public void Apply() => Theme.ApplyTheme(ThemePrefs(), renderer: _getRenderer());

    public string Signature()
    {
        // TODO[integration]: get_theme_signature lives on vibekit.
        var tp = ThemePrefs();
        return $"{tp.Mode}:{tp.FollowSystemTheme}:{tp.Brightness:F2}";
    }

    public void ApplyAndSave()
    {
        Apply();
        _prefs.Save(_prefs.Get<OmfiThemePrefs>());
    }

    public void ToggleModeQuick()
    {
        var current = GetEffectiveMode();
        var prefs = ThemePrefs();
        prefs.FollowSystemTheme = false;
        prefs.Mode = current == LightMode ? DarkMode : LightMode;
        ApplyAndSave();
    }

    public int GetEffectiveMode()
    {
        // TODO[integration]: resolve_effective_theme_mode belongs to vibekit.
        // Fallback: pinned mode wins when follow_system_theme is false.
        var prefs = ThemePrefs();
        return prefs.FollowSystemTheme ? DarkMode : prefs.Mode;
    }

    public string GetModeIcon()
    {
        var prefs = ThemePrefs();
        if (prefs.FollowSystemTheme) return "circle-half-stroke";
        return GetEffectiveMode() == LightMode ? "sun" : "moon";
    }

    public string GetModeTooltip()
    {
        var prefs = ThemePrefs();
        var current = GetEffectiveMode() == LightMode ? "light" : "dark";
        if (prefs.FollowSystemTheme)
        {
            return $"Following the automatic day/night heuristic and currently {current}. " +
                "Click to pin the opposite mode. Full controls live in Edit > Preferences > Appearance.";
        }
        var opposite = current == "light" ? "dark" : "light";
        return $"Click to switch to {opposite} mode. " +
            "Full controls live in Edit > Preferences > Appearance.";
    }
}

/// <summary>
/// Expose the compact theme-mode rail affordance for the live theme lane.
/// Port of Python <c>OmfiThemeChromeProvider</c>.
/// </summary>
public sealed class OmfiThemeChromeProvider
{
    public string ProviderId => "oomfi-theme-mode";
    public int Priority => 20;

    private readonly OmfiTheme _theme;

    public OmfiThemeChromeProvider(OmfiTheme theme)
    {
        _theme = theme;
    }

    private float Width()
    {
        // TODO[integration]: ImGui.CalcTextSize returns Vec2; use current
        // style's frame padding once Vibekit.Core exposes Im.Style helper.
        var padded = ImGui.CalcTextSize(_theme.GetModeIcon()).X +
            ImGui.GetStyle().FramePadding.X * 2f;
        return Math.Max(ImGui.GetFrameHeight(), padded);
    }

    // TODO[integration]: ChromeRailProvider interface + ChromeRailItem + ChromeRailStrip
    // types are in Vibekit.Core.Chrome. The real item wiring will be:
    //   ChromeRailItem.Button("theme_mode_toggle", _theme.GetModeIcon,
    //       anchor: ChromeRailAnchor.MenuRight, width: Width,
    //       tooltip: _theme.GetModeTooltip,
    //       onClick: _theme.ToggleModeQuick, priority: 20)
}
