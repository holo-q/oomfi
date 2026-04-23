using System.Reflection;
using Vibekit.Core.Render;
using Vibekit.Platform.Theme;
using Vibekit.Platform.Render;

namespace Oomfi;

/// <summary>
/// oomfi theme — color palette and style configuration.
///
/// Defines the visual identity for the oomfi node editor. Delegates to
/// vibekit's configurable theme engine for ImGui/ImPlot styling, and
/// maintains a ComfyUI slot-type color map for node rendering.
///
/// One subtle integration seam matters here: the node canvas
/// checkerboard is rendered by the backend shader, not by ImGui style
/// colors. When light mode is active we must explicitly sync that shader
/// from the resolved theme palette, or the canvas stays on the
/// renderer's dark defaults even though the rest of the app re-themes
/// correctly.
///
/// Port of Python <c>oomfi.prefs.theme</c>.
/// </summary>
public static unsafe class Theme
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.theme");

    /// <summary>
    /// Slot type colors — maps ComfyUI data types to RGBA tuples for node
    /// pins. Kept in sync with the Python SLOT_COLORS dict.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (float, float, float, float)> SlotColors =
        new Dictionary<string, (float, float, float, float)>
        {
            ["IMAGE"]        = (0.35f, 0.60f, 0.90f, 1f),
            ["MODEL"]        = (0.40f, 0.75f, 0.45f, 1f),
            ["CLIP"]         = (0.90f, 0.75f, 0.30f, 1f),
            ["VAE"]          = (0.85f, 0.40f, 0.40f, 1f),
            ["CONDITIONING"] = (0.70f, 0.45f, 0.80f, 1f),
            ["LATENT"]       = (0.55f, 0.80f, 0.70f, 1f),
            ["MASK"]         = (0.60f, 0.60f, 0.60f, 1f),
            ["INT"]          = (0.30f, 0.70f, 0.30f, 1f),
            ["FLOAT"]        = (0.30f, 0.70f, 0.30f, 1f),
            ["STRING"]       = (0.70f, 0.85f, 0.50f, 1f),
            ["CONTROL_NET"]  = (0.45f, 0.80f, 0.90f, 1f),
            ["SAMPLER"]      = (0.80f, 0.55f, 0.70f, 1f),
            ["SIGMAS"]       = (0.65f, 0.50f, 0.85f, 1f),
            ["NOISE"]        = (0.75f, 0.65f, 0.55f, 1f),
            ["GUIDER"]       = (0.60f, 0.75f, 0.45f, 1f),
        };

    // Transition-trace bookkeeping: last applied state string.
    private static string? _lastThemeApplyState;

    private static string ThemeApplyState(OmfiThemePrefs themePrefs, object? renderer)
    {
        var mode         = themePrefs.Mode == 0 ? "dark" : "light";
        var rendererName = renderer?.GetType().Name ?? "<none>";
        var accent       = string.Join(",", themePrefs.Accent.Select(v => v.ToString("F3")));
        var accentBg     = string.Join(",", themePrefs.AccentBg.Select(v => v.ToString("F3")));
        return $"mode={mode} follow={(themePrefs.FollowSystemTheme ? 1 : 0)} " +
               $"brightness={themePrefs.Brightness:F2} accent=({accent}) " +
               $"accent_bg=({accentBg}) renderer={rendererName}";
    }

    /// <summary>
    /// Drive the backend checker shader from the active vibekit palette.
    /// Port of Python <c>sync_canvas_checker</c>. The renderer parameter
    /// is duck-typed in Python; here it is <c>object?</c> and we use
    /// reflection to avoid a hard dependency on the concrete renderer.
    /// </summary>
    public static void SyncCanvasChecker(object? renderer)
    {
        if (renderer is null) return;
        var palette = HoloqTheme.ResolveActiveThemePalette();
        Invoke(renderer, "SetCanvasCheckerColors", palette[PaletteSlot.BgChild], palette[PaletteSlot.BgFrame]);
        Invoke(renderer, "SetCanvasCheckerContrastRange", 0f, 1f);
    }

    /// <summary>
    /// Apply oomfi's visual identity — vibekit base + ImPlot + canvas
    /// checker. Port of Python <c>apply_theme</c>.
    /// </summary>
    public static void ApplyTheme(OmfiThemePrefs themePrefs, object? renderer = null)
    {
        var state = ThemeApplyState(themePrefs, renderer);
        if (state != _lastThemeApplyState)
        {
            _trace.TraceTransition("theme.apply",
                from: _lastThemeApplyState ?? "<init>", to: state);
            _lastThemeApplyState = state;
        }
        var adapter = new ThemePrefsAdapter(themePrefs);
        HoloqTheme.ApplyHoloqTheme(adapter);
        HoloqTheme.ApplyHoloqImplotTheme(adapter);
        SyncCanvasChecker(renderer);
    }

    /// <summary>
    /// Install oomfi's real runtime fonts for both AppKit and smoke
    /// harnesses. The render-smoke harness must not silently drift onto
    /// imgui defaults while the product runs on Noto Sans + FA icons.
    /// Keep the font bootstrap shared so screenshots, node sizing, and
    /// dynamic zoom-bake behavior remain faithful to the live AppKit path.
    ///
    /// Port of Python <c>install_oomfi_fonts</c>. Returns a 3-tuple of
    /// (regular, bold, node_font_source) as typed font contracts.
    /// </summary>
    public static (INodeFont? Font, INodeFont? FontBold, INodeFontSource? NodeFontSource)
        InstallOomfiFonts(object impl)
    {
        var assets  = Path.Combine(AppContext.BaseDirectory, "gui", "assets");
        var regular = Path.Combine(assets, "NotoSans.ttf");
        var bold    = Path.Combine(assets, "NotoSans_Condensed-ExtraBold.ttf");
        var icons   = Path.Combine(assets, "Font_Awesome_6_Free-Solid-900.otf");

        if (File.Exists(regular))
        {
            var pair = Fonts.InstallFontPairWithIcons(
                impl,
                regularFontPath: regular,
                regularFontSize: 16f,
                boldFontPath: File.Exists(bold) ? bold : null,
                iconPath: File.Exists(icons) ? icons : null,
                iconSize: 14f);
            _trace.TraceEvent("fonts.loaded", $"NotoSans 16px assets={assets}");
            var regularFont = new NodeFont("noto-sans", 16f, pair.Regular);
            var boldFont    = new NodeFont("noto-sans-bold", 16f, pair.Bold);
            return (regularFont, boldFont, new NodeFontSource(regularFont, boldFont));
        }

        _trace.TraceEvent("fonts.assets_missing", assets);
        var io = ImGui.GetIO();
        io.Fonts.Clear();
        var font   = io.Fonts.AddFontDefault();
        var handle = font.NativePtr is null ? IntPtr.Zero : (IntPtr)font.NativePtr;
        Fonts.RebuildFontAtlas(impl);
        var defaultFont = new NodeFont("imgui-default", 16f, handle);
        return (defaultFont, defaultFont, new NodeFontSource(defaultFont));
    }

    private static void Invoke(object target, string name, params object[] args)
    {
        var method = target.GetType().GetMethod(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        method?.Invoke(target, args);
    }

    private sealed class ThemePrefsAdapter : IThemePrefs
    {
        private readonly OmfiThemePrefs _prefs;

        public ThemePrefsAdapter(OmfiThemePrefs prefs)
        {
            this._prefs = prefs;
        }

        public Vec4      Accent                     => ToVec4(_prefs.Accent, new Vec4(0.80f, 0.16f, 0.16f, 1.00f));
        public Vec4      AccentBg                   => ToVec4(_prefs.AccentBg, new Vec4(0.61f, 0.23f, 0.23f, 1.00f));
        public float     Brightness                 => _prefs.Brightness;
        public ThemeMode Mode                       => _prefs.Mode == 1 ? ThemeMode.Light : ThemeMode.Dark;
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
