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
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.prefs.appearance");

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
        var t        = _theme;
        var accent   = string.Join(",", t.Accent.Select(v => v.ToString("F3")));
        var accentBg = string.Join(",", t.AccentBg.Select(v => v.ToString("F3")));
        return $"mode={t.Mode} follow={(t.FollowSystemTheme ? 1 : 0)} " +
               $"brightness={t.Brightness:F2} accent=({accent}) accent_bg=({accentBg}) " +
               $"selection={t.NodeSelectionHighlightMode} context={t.NodeContextHighlightMode}";
    }

    private void TraceThemeChange()
    {
        var state = ThemeState();
        if (state == _lastThemeState) return;
        _trace.TraceTransition("prefs.theme.edit", from: _lastThemeState, to: state);
        _lastThemeState = state;
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new PrefTabGroup(PrefTabGroupKind.Standard, GuiStandard),
        new PrefTabGroup(PrefTabGroupKind.Extension, GuiExtensions),
    ];

    public void Gui()
    {
        foreach (var group in PrefGroups()) group.Render();
    }

    private void GuiModePref()
    {
        var prefs    = _theme;
        var defaults = OmfiThemePrefs.CreateDefault();

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Text("Mode");
        PrefEditor.Tooltip(
            "Dark/light base palette preview using the current accent and brightness");

        ImGui.TableNextColumn();
        var modified = prefs.Mode != defaults.Mode;
        if (ModeSwatchButton(label: "Dark", mode: DarkMode, uid: "theme_mode_dark"))
        {
            prefs.Mode = DarkMode;
            PersistTheme();
        }
        ImGui.SameLine();
        if (ModeSwatchButton(label: "Light", mode: LightMode, uid: "theme_mode_light"))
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
        var selected = _theme.Mode == mode && !_theme.FollowSystemTheme;
        var palette = HoloqTheme.ResolveThemePalette(new ThemePrefsAdapter(
            _theme,
            modeOverride: mode,
            followSystemThemeOverride: false));
        var draw    = ImGui.GetWindowDrawList();
        var pos     = ImGui.GetCursorScreenPos();
        var size    = new Vector2(84, 34);
        var clicked = ImGui.InvisibleButton($"##{uid}", size);

        var xmin    = pos.X;
        var ymin    = pos.Y;
        var xmax    = pos.X + size.X;
        var ymax    = pos.Y + size.Y;
        var mid     = xmin + size.X * 0.62f;
        var headerY = ymin + 8f;
        var accentY = ymin + size.Y * 0.52f;

        draw.AddRectFilled(pos, new Vector2(xmax, ymax), Color(palette[PaletteSlot.BgChild]), 8f);
        draw.AddRectFilled(new Vector2(xmin + 4f, ymin + 4f), new Vector2(mid - 2f, ymax - 4f), Color(palette[PaletteSlot.BgFrame]), 5f);
        draw.AddRectFilled(new Vector2(mid + 2f, ymin + 4f), new Vector2(xmax - 4f, ymax - 4f), Color(palette[PaletteSlot.Accent]), 5f);
        draw.AddRectFilled(new Vector2(xmin + 9f, headerY), new Vector2(mid - 9f, headerY + 4f), Color(palette[PaletteSlot.Text]), 2f);
        draw.AddRectFilled(new Vector2(xmin + 9f, accentY), new Vector2(mid - 16f, accentY + 3f), Color(palette[PaletteSlot.Text]), 1.5f);

        var border = selected ? palette[PaletteSlot.Accent] : palette[PaletteSlot.Border];
        draw.AddRect(pos, new Vector2(xmax, ymax), Color(border), 8f, ImDrawFlags.None, selected ? 2f : 1f);
        if (ImGui.IsItemHovered())
            PrefEditor.Tooltip($"{label} palette preview");
        return clicked;
    }

    private void GuiStandard()
    {
        var prefs    = _theme;
        var defaults = OmfiThemePrefs.CreateDefault();

        if (PrefEditor.BeginTable("appearance_standard", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Theme");

            GuiModePref();
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowSliderFloat("Brightness",
                    prefs.Brightness, defaults.Brightness, "theme_brightness",
                    vmin: 0.5f, vmax: 1.5f, fmt: "%.2f",
                    tip: "Overall brightness"),
                prefs, nameof(prefs.Brightness), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowColor("Accent",
                    prefs.Accent, defaults.Accent, "theme_accent",
                    tip: "Primary accent color"),
                prefs, nameof(prefs.Accent), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowColor("Accent BG",
                    prefs.AccentBg, defaults.AccentBg, "theme_accent_bg",
                    tip: "Background tint"),
                prefs, nameof(prefs.AccentBg), persist: PersistTheme);
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowCheckbox("Follow System",
                    prefs.FollowSystemTheme, defaults.FollowSystemTheme, "theme_follow",
                    tip: "Auto dark/light based on time"),
                prefs, nameof(prefs.FollowSystemTheme), persist: PersistTheme);

            PrefEditor.EndTable();
        }
    }

    private void GuiExtensions()
    {
        var prefs    = _theme;
        var defaults = OmfiThemePrefs.CreateDefault();

        if (PrefEditor.BeginTable("appearance_extensions", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Node Editor");

            GuiRoutedColorPref(
                label: "Node Selection",
                modeAttr: nameof(prefs.NodeSelectionHighlightMode),
                colorAttr: nameof(prefs.NodeSelectionHighlightColor),
                modeId: "theme_node_selection_mode",
                colorId: "theme_node_selection_color",
                modeTip: "Selected-node ring and marquee source: theme-aligned ink, accent, or custom color",
                colorTip: "Custom selected-node ring and marquee color");
            GuiRoutedColorPref(
                label: "Node Context",
                modeAttr: nameof(prefs.NodeContextHighlightMode),
                colorAttr: nameof(prefs.NodeContextHighlightColor),
                modeId: "theme_node_context_mode",
                colorId: "theme_node_context_color",
                modeTip: "Right-click context target outline source: theme-aligned ink, accent, or custom color",
                colorTip: "Custom right-click context target outline color");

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
        var prefs    = _theme;
        var defaults = OmfiThemePrefs.CreateDefault();
        var palette  = HoloqTheme.ResolveThemePalette(new ThemePrefsAdapter(prefs));
        var style = HoloqTheme.ResolveNodeEditorStyle(new ThemePrefsAdapter(
            prefs,
            selectionModeOverride: modeAttr == nameof(prefs.NodeSelectionHighlightMode) ? 0 : null,
            contextModeOverride: modeAttr == nameof(prefs.NodeContextHighlightMode) ? 0 : null));

        var themeLane = modeAttr == nameof(prefs.NodeSelectionHighlightMode)
            ? (Vec4)style["node_border_selected"]
            : (Vec4)style["node_border_context"];
        var accentLane = palette[PaletteSlot.AccentActive];

        var currentMode  = (int)PrefEditor.GetAttr(prefs, modeAttr)!;
        var currentColor = ToTuple((float[])PrefEditor.GetAttr(prefs, colorAttr)!);
        var defaultMode  = (int)PrefEditor.GetAttr(defaults, modeAttr)!;
        var defaultColor = ToTuple((float[])PrefEditor.GetAttr(defaults, colorAttr)!);

        var result = PrefEditor.RowRoutedColor(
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
            this._prefs                     = prefs;
            this._modeOverride              = modeOverride;
            this._followSystemThemeOverride = followSystemThemeOverride;
            this._selectionModeOverride     = selectionModeOverride;
            this._contextModeOverride       = contextModeOverride;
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
