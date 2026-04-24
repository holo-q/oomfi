using System.Numerics;
using Vibekit.Platform.Theme;

namespace Oomfi;

/// <summary>
/// Theme preferences — live-applied on change.
///
/// "Appearance" is the clearest place to telegraph the provenance split:
/// base theme controls come from shared AppKit/vibekit behavior, while
/// oomfi layers node-specific highlight policy and source-export
/// affordances on top. Keep that split structural so the generic
/// PreferencesWindow can label it automatically instead of every host app
/// hand-rolling its own headers.
///
/// Port of Python <c>oomfi.prefs.tabs.appearance_tab.AppearanceTab</c>.
/// </summary>
public sealed class AppearanceTab : IPrefTab
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.prefs.appearance");

    private const int DarkMode  = 0;
    private const int LightMode = 1;

    public string TabId    => "appearance";
    public string TabIcon  => "palette";
    public string TabLabel => "Appearance";

    private readonly OmfiThemePrefs _theme;
    private readonly Action         _onThemeChanged;
    private readonly Action<string> _notify;
    private          string         _lastThemeState;

    public AppearanceTab(
        OmfiThemePrefs theme,
        Action onThemeChanged,
        Action<string> notify)
    {
        _theme          = theme;
        _onThemeChanged = onThemeChanged;
        _notify         = notify;
        _lastThemeState = ThemeState();
    }

    /// <summary>
    /// Persist and live-apply the current appearance state. The menu-rail
    /// quick switch and Preferences > Appearance must stay on one truth
    /// path so theme changes remain reversible and predictable.
    /// </summary>
    private void PersistTheme()
    {
        TraceThemeChange();
        _onThemeChanged();
    }

    private void CopyThemeSource()
    {
        ImGui.SetClipboardText(OmfiThemePrefs.FormatAsCSharp(_theme));
        _notify("Copied appearance source literal");
    }

    private string ThemeState()
    {
        OmfiThemePrefs t        = _theme;
        string            accent   = string.Join(",", t.Accent.Select(v => v.ToString("F3")));
        string            accentBg = string.Join(",", t.AccentBg.Select(v => v.ToString("F3")));
        return $"mode={t.Mode} follow={(t.FollowSystemTheme ? 1 : 0)} " +
               $"brightness={t.Brightness:F2} accent=({accent}) accent_bg=({accentBg}) " +
               $"selection={t.NodeSelectionHighlightMode} context={t.NodeContextHighlightMode}";
    }

    private void TraceThemeChange()
    {
        string state = ThemeState();
        if (state == _lastThemeState) return;
        _log.TraceTransition("prefs.theme.edit", _lastThemeState, state);
        _lastThemeState = state;
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new(PrefTabGroupKind.Standard, GuiStandard),
        new(PrefTabGroupKind.Extension, GuiExtensions)
    ];

    public void Gui()
    {
        foreach (PrefTabGroup group in PrefGroups()) group.Render();
    }

    private void GuiModePref()
    {
        OmfiThemePrefs prefs    = _theme;
        OmfiThemePrefs defaults = OmfiThemePrefs.CreateDefault();

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Text("Mode");
        PrefEditor.Tooltip(
            "Dark/light base palette preview using the current accent and brightness");

        ImGui.TableNextColumn();
        bool modified = prefs.Mode != defaults.Mode;
        if (ModeSwatchButton("Dark", DarkMode, "theme_mode_dark"))
        {
            prefs.Mode = DarkMode;
            PersistTheme();
        }
        ImGui.SameLine();
        if (ModeSwatchButton("Light", LightMode, "theme_mode_light"))
        {
            prefs.Mode = LightMode;
            PersistTheme();
        }
        if (PrefEditor.ResetButton("theme_mode", modified))
        {
            prefs.Mode = defaults.Mode;
            PersistTheme();
        }
    }

    /// <summary>
    /// Draw a compact palette-preview swatch button. Uses the window
    /// draw list directly to render the three-tone layout (bg, surface,
    /// accent) with small bars that hint at text rows, matching the
    /// Python version visually.
    /// </summary>
    private bool ModeSwatchButton(string label, int mode, string uid)
    {
        bool selected = _theme.Mode == mode && !_theme.FollowSystemTheme;
        ThemePalette palette = HoloqTheme.ResolveThemePalette(new ThemePrefsAdapter(
            _theme,
            mode,
            false));
        ImDrawListPtr draw    = ImGui.GetWindowDrawList();
        Vector2       pos     = ImGui.GetCursorScreenPos();
        Vector2       size    = new(84, 34);
        bool           clicked = ImGui.InvisibleButton($"##{uid}", size);

        float xmin    = pos.X;
        float ymin    = pos.Y;
        float xmax    = pos.X + size.X;
        float ymax    = pos.Y + size.Y;
        float mid     = xmin + size.X * 0.62f;
        float headerY = ymin + 8f;
        float accentY = ymin + size.Y * 0.52f;

        draw.AddRectFilled(pos, new Vector2(xmax, ymax), Color(palette[PaletteSlot.BgChild]), 8f);
        draw.AddRectFilled(new Vector2(xmin + 4f, ymin + 4f), new Vector2(mid - 2f, ymax - 4f), Color(palette[PaletteSlot.BgFrame]), 5f);
        draw.AddRectFilled(new Vector2(mid + 2f, ymin + 4f), new Vector2(xmax - 4f, ymax - 4f), Color(palette[PaletteSlot.Accent]), 5f);
        draw.AddRectFilled(new Vector2(xmin + 9f, headerY), new Vector2(mid - 9f, headerY + 4f), Color(palette[PaletteSlot.Text]), 2f);
        draw.AddRectFilled(new Vector2(xmin + 9f, accentY), new Vector2(mid - 16f, accentY + 3f), Color(palette[PaletteSlot.Text]), 1.5f);

        Vec4 border = selected ? palette[PaletteSlot.Accent] : palette[PaletteSlot.Border];
        draw.AddRect(pos, new Vector2(xmax, ymax), Color(border), 8f, ImDrawFlags.None, selected ? 2f : 1f);
        if (ImGui.IsItemHovered())
            PrefEditor.Tooltip($"{label} palette preview");
        return clicked;
    }

    private void GuiStandard()
    {
        OmfiThemePrefs prefs    = _theme;
        OmfiThemePrefs defaults = OmfiThemePrefs.CreateDefault();

        if (PrefEditor.BeginTable("appearance_standard", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Theme");

            GuiModePref();
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowSliderFloat("Brightness",
                    prefs.Brightness, defaults.Brightness, "theme_brightness",
                    0.5f, 1.5f, "%.2f",
                    "Overall brightness"),
                prefs, nameof(prefs.Brightness), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowColor("Accent",
                    prefs.Accent, defaults.Accent, "theme_accent",
                    "Primary accent color"),
                prefs, nameof(prefs.Accent), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowColor("Accent BG",
                    prefs.AccentBg, defaults.AccentBg, "theme_accent_bg",
                    "Background tint"),
                prefs, nameof(prefs.AccentBg), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowCheckbox("Follow System",
                    prefs.FollowSystemTheme, defaults.FollowSystemTheme, "theme_follow",
                    "Auto dark/light based on time"),
                prefs, nameof(prefs.FollowSystemTheme), persist: PersistTheme);

            PrefEditor.EndTable();
        }
    }

    private void GuiExtensions()
    {
        OmfiThemePrefs prefs    = _theme;
        OmfiThemePrefs defaults = OmfiThemePrefs.CreateDefault();

        if (PrefEditor.BeginTable("appearance_extensions", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Node Editor");

            GuiRoutedColorPref(
                "Node Selection",
                nameof(prefs.NodeSelectionHighlightMode),
                nameof(prefs.NodeSelectionHighlightColor),
                "theme_node_selection_mode",
                "theme_node_selection_color",
                "Selected-node ring and marquee source: theme-aligned ink, accent, or custom color",
                "Custom selected-node ring and marquee color");
            GuiRoutedColorPref(
                "Node Context",
                nameof(prefs.NodeContextHighlightMode),
                nameof(prefs.NodeContextHighlightColor),
                "theme_node_context_mode",
                "theme_node_context_color",
                "Right-click context target outline source: theme-aligned ink, accent, or custom color",
                "Custom right-click context target outline color");

            PrefEditor.Section("Source");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled("Export");
            PrefEditor.Tooltip(
                "Copy the current appearance as the real DEFAULT_THEME_PREFS C# literal");

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Copy Current As Source")) CopyThemeSource();

            PrefEditor.EndTable();
        }
    }

    private void GuiRoutedColorPref(
        string label,
        string modeAttr,
        string colorAttr,
        string modeId,
        string colorId,
        string modeTip,
        string colorTip)
    {
        OmfiThemePrefs prefs    = _theme;
        OmfiThemePrefs defaults = OmfiThemePrefs.CreateDefault();
        ThemePalette   palette  = HoloqTheme.ResolveThemePalette(new ThemePrefsAdapter(prefs));
        IReadOnlyDictionary<string, object> style = HoloqTheme.ResolveNodeEditorStyle(new ThemePrefsAdapter(
            prefs,
            selectionModeOverride: modeAttr == nameof(prefs.NodeSelectionHighlightMode) ? 0 : null,
            contextModeOverride: modeAttr == nameof(prefs.NodeContextHighlightMode) ? 0 : null));

        Vec4 themeLane = modeAttr == nameof(prefs.NodeSelectionHighlightMode)
            ? (Vec4)style["node_border_selected"]
            : (Vec4)style["node_border_context"];
        Vec4 accentLane = palette[PaletteSlot.AccentActive];

        int                                  currentMode  = (int)PrefEditor.GetAttr(prefs, modeAttr)!;
        (float R, float G, float B, float A) currentColor = ToTuple((float[])PrefEditor.GetAttr(prefs, colorAttr)!);
        int                                  defaultMode  = (int)PrefEditor.GetAttr(defaults, modeAttr)!;
        (float R, float G, float B, float A) defaultColor = ToTuple((float[])PrefEditor.GetAttr(defaults, colorAttr)!);

        RoutedColorEditResult result = PrefEditor.RowRoutedColor(
            label,
            currentMode,
            currentColor,
            defaultMode,
            defaultColor,
            modeId,
            modeColors: (ToTuple(themeLane), ToTuple(accentLane), currentColor),
            tip: modeTip,
            colorTip: colorTip);

        if (!result.Changed) return;
        PrefEditor.CommitPrefEdit(new EditResult(true, result.Mode), prefs, modeAttr, persist: () => { });
        PrefEditor.CommitPrefEdit(new EditResult(true, ToArray(result.Color)), prefs, colorAttr, persist: PersistTheme);
    }

    private static uint Color(Vec4 value) => ImGui.ColorConvertFloat4ToU32(value);

    private static (float R, float G, float B, float A) ToTuple(Vec4 value) =>
        (value.X, value.Y, value.Z, value.W);

    private static (float R, float G, float B, float A) ToTuple(float[] value) =>
        value.Length >= 4 ? (value[0], value[1], value[2], value[3]) : (0f, 0f, 0f, 1f);

    private static float[] ToArray((float R, float G, float B, float A) value) =>
        [value.R, value.G, value.B, value.A];

    private sealed class ThemePrefsAdapter : IThemePrefs
    {
        private readonly OmfiThemePrefs _prefs;
        private readonly int?           _modeOverride;
        private readonly bool?          _followSystemThemeOverride;
        private readonly int?           _selectionModeOverride;
        private readonly int?           _contextModeOverride;

        public ThemePrefsAdapter(
            OmfiThemePrefs prefs,
            int? modeOverride = null,
            bool? followSystemThemeOverride = null,
            int? selectionModeOverride = null,
            int? contextModeOverride = null)
        {
            _prefs                     = prefs;
            _modeOverride              = modeOverride;
            _followSystemThemeOverride = followSystemThemeOverride;
            _selectionModeOverride     = selectionModeOverride;
            _contextModeOverride       = contextModeOverride;
        }

        public Vec4      Accent                     => ToVec4(_prefs.Accent, new Vec4(0.80f, 0.16f, 0.16f, 1.00f));
        public Vec4      AccentBg                   => ToVec4(_prefs.AccentBg, new Vec4(0.61f, 0.23f, 0.23f, 1.00f));
        public float     Brightness                 => _prefs.Brightness;
        public ThemeMode Mode                       => (_modeOverride ?? _prefs.Mode) == LightMode ? ThemeMode.Light : ThemeMode.Dark;
        public bool      FollowSystemTheme          => _followSystemThemeOverride ?? _prefs.FollowSystemTheme;
        public int       NodeSelectionHighlightMode => _selectionModeOverride ?? _prefs.NodeSelectionHighlightMode;

        public Vec4 NodeSelectionHighlightColor =>
            ToVec4(_prefs.NodeSelectionHighlightColor, new Vec4(1f, 1f, 1f, 1f));

        public int NodeContextHighlightMode => _contextModeOverride ?? _prefs.NodeContextHighlightMode;

        public Vec4 NodeContextHighlightColor =>
            ToVec4(_prefs.NodeContextHighlightColor, new Vec4(1f, 1f, 1f, 1f));

        private static Vec4 ToVec4(float[] values, Vec4 fallback)
        {
            if (values.Length != 4) return fallback;
            return new Vec4(values[0], values[1], values[2], values[3]);
        }
    }
}
