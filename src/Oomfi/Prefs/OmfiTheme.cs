using Vibekit.Platform.Theme;

namespace Oomfi.Prefs;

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
    private const int DARK_MODE  = 0;
    private const int LIGHT_MODE = 1;

    private static readonly TraceLogger log = TraceLogger.Get("oomfi.theme");

    private readonly PrefsRegistry _prefs;
    private readonly Func<object?> _getRenderer;

    public OmfiTheme(PrefsRegistry prefs, Func<object?> getRenderer)
    {
        _prefs       = prefs;
        _getRenderer = getRenderer;
    }

    private OmfiThemePrefs ThemePrefs() => _prefs.Get<OmfiThemePrefs>();

    public void Apply()
    {
        OmfiThemePrefs    prefs    = ThemePrefs();
        ThemePrefsAdapter adapter  = new(prefs);
        object?           renderer = _getRenderer();
        log.TraceEvent("theme.runtime.apply", HoloqTheme.GetThemeSignature(adapter));
        HoloqTheme.ApplyHoloqTheme(adapter);
        HoloqTheme.ApplyHoloqImplotTheme(adapter);
        Theme.SyncCanvasChecker(renderer);
    }

    public string Signature() => HoloqTheme.GetThemeSignature(new ThemePrefsAdapter(ThemePrefs()));

    public void ApplyAndSave()
    {
        Apply();
        _prefs.Save(_prefs.Get<OmfiThemePrefs>());
    }

    public void ToggleModeQuick()
    {
        int            current = GetEffectiveMode();
        OmfiThemePrefs prefs   = ThemePrefs();
        prefs.FollowSystemTheme = false;
        prefs.Mode              = current == LIGHT_MODE ? DARK_MODE : LIGHT_MODE;
        ApplyAndSave();
    }

    public int GetEffectiveMode() => (int)HoloqTheme.ResolveEffectiveThemeMode(new ThemePrefsAdapter(ThemePrefs()));

    public string GetModeIcon()
    {
        OmfiThemePrefs prefs = ThemePrefs();
        if (prefs.FollowSystemTheme) return "circle-half-stroke";
        return GetEffectiveMode() == LIGHT_MODE ? "sun" : "moon";
    }

    public string GetModeTooltip()
    {
        OmfiThemePrefs prefs   = ThemePrefs();
        string            current = GetEffectiveMode() == LIGHT_MODE ? "light" : "dark";
        if (prefs.FollowSystemTheme)
        {
            return $"Following the automatic day/night heuristic and currently {current}. " +
                   "Click to pin the opposite mode. Full controls live in Edit > Preferences > Appearance.";
        }
        string opposite = current == "light" ? "dark" : "light";
        return $"Click to switch to {opposite} mode. " +
               "Full controls live in Edit > Preferences > Appearance.";
    }

    private sealed class ThemePrefsAdapter : IThemePrefs
    {
        private readonly OmfiThemePrefs _prefs;

        public ThemePrefsAdapter(OmfiThemePrefs prefs)
        {
            _prefs = prefs;
        }

        public Vec4      Accent                     => ToVec4(_prefs.Accent, new Vec4(0.80f, 0.16f, 0.16f, 1.00f));
        public Vec4      AccentBg                   => ToVec4(_prefs.AccentBg, new Vec4(0.61f, 0.23f, 0.23f, 1.00f));
        public float     Brightness                 => _prefs.Brightness;
        public ThemeMode Mode                       => _prefs.Mode == LIGHT_MODE ? ThemeMode.Light : ThemeMode.Dark;
        public bool      FollowSystemTheme          => _prefs.FollowSystemTheme;
        public int       NodeSelectionHighlightMode => _prefs.NodeSelectionHighlightMode;

        public Vec4 NodeSelectionHighlightColor =>
            ToVec4(_prefs.NodeSelectionHighlightColor, new Vec4(1f, 1f, 1f, 1f));

        public int NodeContextHighlightMode => _prefs.NodeContextHighlightMode;

        public Vec4 NodeContextHighlightColor =>
            ToVec4(_prefs.NodeContextHighlightColor, new Vec4(1f, 1f, 1f, 1f));

        private static Vec4 ToVec4(float[] values, Vec4 fallback)
        {
            if (values.Length != 4) return fallback;
            return new Vec4(values[0], values[1], values[2], values[3]);
        }
    }
}

/// <summary>
/// Expose the compact theme-mode rail affordance for the live theme lane.
/// Port of Python <c>OmfiThemeChromeProvider</c>.
/// </summary>
public sealed class OmfiThemeChromeProvider : ChromeRailProvider
{
    public override string ProviderId => "oomfi-theme-mode";
    public override int    Priority   => 20;

    private readonly OmfiTheme _theme;

    public OmfiThemeChromeProvider(OmfiTheme theme)
    {
        _theme = theme;
    }

    private float Width()
    {
        // TODO[integration]: ImGui.CalcTextSize returns Vec2; use current
        // style's frame padding once Vibekit.Core exposes Im.Style helper.
        float padded = ig.CalcTextSize(_theme.GetModeIcon()).X +
                       ig.GetStyle().FramePadding.X * 2f;
        return Math.Max(ig.GetFrameHeight(), padded);
    }

    // TODO[integration]: ChromeRailProvider interface + ChromeRailItem + ChromeRailStrip
    // types are in Vibekit.Core.Chrome. The real item wiring will be:
    //   ChromeRailItem.Button("theme_mode_toggle", _theme.GetModeIcon,
    //       anchor: ChromeRailAnchor.MenuRight, width: Width,
    //       tooltip: _theme.GetModeTooltip,
    //       onClick: _theme.ToggleModeQuick, priority: 20)
}
