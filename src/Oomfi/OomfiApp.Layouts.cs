using System.Text.Json.Nodes;
using Vibekit.Platform.Layout;
using Vibekit.Tracing;
// LayoutPanelBlueprint/LayoutSplitBlueprint expect Vibekit.Platform.Layout.DockSide
// (there are two DockSide enums — Core's is for runtime dock math, Layout's is
// for blueprint preset descriptors). Alias to the Platform one explicitly.
using DockSide = Vibekit.Platform.Layout.DockSide;

// Port of oomfi/app_layouts.py — layout preset domain: blueprints, migration,
// and per-layout window config.
//
// This partial owns the full layout-preset vocabulary: built-in workspace
// blueprints (Nodes, Bench), the window-class→name mapping, per-layout
// window config factories, and the migration state machine that evolves
// legacy saved layouts into the current schema.
//
// The layer violation (layout blueprints necessarily reference GUI window
// types) lives in its natural home on the app, rather than polluting
// Oomfi.Prefs.
namespace Oomfi;

public partial class OomfiApp
{
    // ════════════════════════════════════════════════════════════════════
    // Constants
    // ════════════════════════════════════════════════════════════════════

    public const  string NodesLayoutName = "Nodes";
    public const  string BenchLayoutName = "Bench";
    private const string NodesWindowName = "Nodes";

    /// <summary>
    /// Window-type → persisted layout name mapping. The Python source keys
    /// this by `type` objects; in C# we key by `Type` with the same name
    /// value.
    /// </summary>
    private static readonly Dictionary<Type, string> _layoutWindowNames = new()
    {
        [typeof(BenchWindow)]       = "Bench",
        [typeof(ConsoleWindow)]     = "Console",
        [typeof(DrawerWindow)]      = "Drawer",
        [typeof(GalleryWindow)]     = "Gallery",
        [typeof(HistoryWindow)]     = "History",
        [typeof(NodesWindow)]       = NodesWindowName,
        [typeof(PreferencesWindow)] = "Preferences",
        [typeof(PreviewWindow)]     = "Preview",
        [typeof(PropertiesWindow)]  = "Properties",
        [typeof(QueueWindow)]       = "Queue"
    };

    private static string GetLayoutWindowName(object @ref)
    {
        if (@ref is string s) return s;
        if (@ref is Type t)
            return _layoutWindowNames.TryGetValue(t, out string? n) ? n : t.Name;
        return @ref.ToString() ?? "";
    }

    // LayoutBlueprint.WindowConfig is a JsonObject carrier keyed by window name.
    // Built-in presets still author defaults with small dictionaries because the
    // values are literal knobs, then normalize once at the layout boundary.
    private static Dictionary<string, JsonObject> GetLayoutWindowConfig(
        Dictionary<object, Dictionary<string, object>> config)
    {
        Dictionary<string, JsonObject> result = new();
        foreach ((object @ref, Dictionary<string, object> value) in config)
            result[GetLayoutWindowName(@ref)] = JsonObjectFromConfig(value);
        return result;
    }

    private static Dictionary<string, JsonObject> GetLayoutWindowConfig(
        Dictionary<string, JsonObject> config)
    {
        Dictionary<string, JsonObject> result = new();
        foreach ((string name, JsonObject value) in config)
            result[name] = CloneJsonObject(value);
        return result;
    }

    private static JsonObject JsonObjectFromConfig(IReadOnlyDictionary<string, object> config)
    {
        JsonObject result = new();
        foreach ((string key, object value) in config)
            result[key] = JsonValue.Create(value);
        return result;
    }

    private static JsonObject CloneJsonObject(JsonObject obj) => (JsonObject)obj.DeepClone();

    // ════════════════════════════════════════════════════════════════════
    // Config factory helpers
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Built-in per-layout Gallery behavior defaults.
    ///
    /// The same Gallery window surface serves two different worlds:
    /// filesystem browsing in the classic Nodes layout, and workflow-scoped
    /// output history in Bench. These defaults belong to the layout preset,
    /// not global prefs, so switching workspace changes the Gallery's intent
    /// too.
    /// </summary>
    private static Dictionary<string, object> MkGalleryLayoutConfig(
        string mode,
        string presentation,
        string primaryAction,
        string shiftAction,
        bool loadEmbeddedWorkflowOnClick,
        string historyScope = "active_workflow") =>
        new()
        {
            ["mode"]                            = mode,
            ["presentation"]                    = presentation,
            ["primary_action"]                  = primaryAction,
            ["shift_action"]                    = shiftAction,
            ["load_embedded_workflow_on_click"] = loadEmbeddedWorkflowOnClick,
            ["history_scope"]                   = historyScope
        };

    /// <summary>
    /// Built-in per-layout Drawer presentation defaults.
    /// Bench's linear workflow surface needs a small amount of chrome
    /// state that belongs to the workspace, not the global app. Seed it
    /// here so the Drawer gear menu persists through the existing layout
    /// config system instead of becoming another one-off prefs channel.
    /// </summary>
    private static Dictionary<string, object> MkDrawerLayoutConfig(bool showNodeMeta) =>
        new()
        {
            // Keys match DrawerWindowConfig property names so SectionSerializer
            // reflection picks them up at restore time.
            [nameof(DrawerWindowConfig.ShowNodeMeta)] = showNodeMeta
        };

    /// <summary>
    /// Built-in per-layout History window defaults. History is now
    /// global-first, but scope and presentation still belong to the active
    /// workspace. Nodes benefits from a denser table, while Bench wants
    /// a more visual strip/grid surface nearby.
    /// </summary>
    private static Dictionary<string, object> MkHistoryLayoutConfig(
        string scope,
        string presentation,
        string primaryAction = "select_output",
        string shiftAction = "show_on_bench") =>
        new()
        {
            [nameof(HistoryWindowConfig.Scope)]         = scope,
            [nameof(HistoryWindowConfig.Presentation)]  = presentation,
            [nameof(HistoryWindowConfig.PrimaryAction)] = primaryAction,
            [nameof(HistoryWindowConfig.ShiftAction)]   = shiftAction
        };

    // ════════════════════════════════════════════════════════════════════
    // Built-in layout blueprints
    // ════════════════════════════════════════════════════════════════════

    // Helper: project Type[] to the short window-name strings the
    // LayoutPanelBlueprint.Windows list expects. Mirrors Python where the
    // blueprints stored type references but the layout system keyed by name.
    private static List<string> WindowsByType(params Type[] types) =>
        types.Select(t => GetLayoutWindowName(t)).ToList();

    // All vibekit Layout blueprint types use init-only property classes (no
    // positional ctors). We rebuild the blueprints using C# object-initializer
    // syntax and project Type[] → string[] through WindowsByType/WindowConfig
    // so the Python-flavored Type-keyed authoring stays readable.
    private static readonly LayoutBlueprint _nodesLayoutBlueprint = new()
    {
        OpenWindows = WindowsByType(typeof(NodesWindow)),
        Panels =
        [
            new LayoutPanelBlueprint
            {
                PanelId   = "inspect",
                Direction = DockSide.Right,
                Ratio     = 0.33f,
                Windows = WindowsByType(
                    typeof(PropertiesWindow),
                    typeof(PreviewWindow),
                    typeof(HistoryWindow),
                    typeof(GalleryWindow),
                    typeof(QueueWindow),
                    typeof(ConsoleWindow),
                    typeof(PreferencesWindow))
            }
        ],
        Root = null,
        WindowConfig = GetLayoutWindowConfig(new Dictionary<object, Dictionary<string, object>>
        {
            [typeof(DrawerWindow)] = MkDrawerLayoutConfig(false),
            [typeof(HistoryWindow)] = MkHistoryLayoutConfig(
                "workflow",
                "table",
                "select_output",
                "show_on_bench"),
            [typeof(GalleryWindow)] = MkGalleryLayoutConfig(
                "filesystem",
                "grid",
                "load_embedded_workflow_or_select",
                "lightbox",
                true,
                "active_workflow")
        })
    };

    private static readonly LayoutBlueprint _benchLayoutBlueprint = new()
    {
        OpenWindows = WindowsByType(
            typeof(DrawerWindow),
            typeof(BenchWindow),
            typeof(GalleryWindow),
            typeof(HistoryWindow)),
        Panels = [],
        Root = new LayoutSplitBlueprint
        {
            Direction = DockSide.Left,
            Ratio     = 0.24f,
            SplitId   = "bench_shell",
            AtDir = new LayoutPanelBlueprint
            {
                PanelId   = "drawer",
                Direction = DockSide.Left,
                Ratio     = 0.24f,
                Windows   = WindowsByType(typeof(DrawerWindow))
            },
            Opposite = new LayoutSplitBlueprint
            {
                Direction = DockSide.Down,
                Ratio     = 0.24f,
                SplitId   = "bench_main",
                AtDir = new LayoutPanelBlueprint
                {
                    PanelId   = "history",
                    Direction = DockSide.Down,
                    Ratio     = 0.24f,
                    Windows   = WindowsByType(typeof(HistoryWindow), typeof(GalleryWindow))
                },
                Opposite = new LayoutPanelBlueprint
                {
                    PanelId   = "bench",
                    Direction = DockSide.Main,
                    Windows   = WindowsByType(typeof(BenchWindow))
                }
            }
        },
        WindowConfig = GetLayoutWindowConfig(new Dictionary<object, Dictionary<string, object>>
        {
            [typeof(DrawerWindow)] = MkDrawerLayoutConfig(false),
            [typeof(HistoryWindow)] = MkHistoryLayoutConfig(
                "global",
                "table",
                "select_output",
                "show_on_bench"),
            [typeof(GalleryWindow)] = MkGalleryLayoutConfig(
                "history",
                "strip",
                "select_output",
                "lightbox",
                false,
                "global")
        })
    };

    private static IReadOnlyList<string> NodesLayoutWindows { get; } =
        _nodesLayoutBlueprint.OpenWindows.Select(t => GetLayoutWindowName(t)).ToList();

    private static IReadOnlyList<string> BenchLayoutWindows { get; } =
        _benchLayoutBlueprint.OpenWindows.Select(t => GetLayoutWindowName(t)).ToList();

    public static IReadOnlyDictionary<string, LayoutBlueprint> BuiltinLayoutBlueprints { get; } =
        new Dictionary<string, LayoutBlueprint>
        {
            [NodesLayoutName] = _nodesLayoutBlueprint,
            [BenchLayoutName] = _benchLayoutBlueprint
        };

    // ════════════════════════════════════════════════════════════════════
    // Migration
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Seed fresh built-in layout presets and reconcile blueprint defaults.
    ///
    /// oomfi's canonical built-in workspaces are "Nodes" and "Bench". On
    /// fresh configs neither preset exists yet; this function seeds both.
    /// On existing configs, it folds new blueprint-level window_config
    /// defaults into the saved builtin presets without disturbing
    /// user-customized dock data.
    ///
    /// The legacy "Default"/"Workflow" rename branches have been removed —
    /// those migrations ran in earlier releases and every shipping config
    /// has long since passed through them.
    /// </summary>
    private static (LayoutPresetsPrefs, ActiveLayoutPrefs) MigrateLayoutPrefs(
        LayoutPresetsPrefs presetsSection,
        ActiveLayoutPrefs activeSection)
    {
        List<string> seededLayouts = new();
        string          activeBefore  = activeSection.Value;

        Dictionary<string, LayoutPreset> presetsByName = presetsSection.Items
            .ToDictionary(p => p.Name, p => p);

        foreach ((string name, LayoutBlueprint blueprint) in BuiltinLayoutBlueprints)
        {
            if (!presetsByName.TryGetValue(name, out LayoutPreset? preset))
            {
                seededLayouts.Add(name);
                preset = new LayoutPreset
                {
                    Name        = name,
                    IniData     = string.Empty,
                    OpenWindows = (name == NodesLayoutName
                        ? NodesLayoutWindows
                        : BenchLayoutWindows).ToList(),
                    WindowConfig = GetLayoutWindowConfig(blueprint.WindowConfig),
                    IsBuiltin    = true
                };
                presetsSection.Items.Add(preset);
                presetsByName[name] = preset;
                continue;
            }

            if (!preset.IsBuiltin) continue;
            if (preset.IniData.Length == 0 && preset.OpenWindows.Count == 0)
            {
                preset.OpenWindows = (name == NodesLayoutName
                    ? NodesLayoutWindows
                    : BenchLayoutWindows).ToList();
            }
            foreach ((string windowName, JsonObject config) in GetLayoutWindowConfig(blueprint.WindowConfig))
            {
                if (!preset.WindowConfig.TryGetValue(windowName, out JsonObject? current))
                {
                    preset.WindowConfig[windowName] = CloneJsonObject(config);
                    continue;
                }
                foreach ((string key, JsonNode? value) in config)
                {
                    if (!current.ContainsKey(key))
                        current[key] = value?.DeepClone();
                }
            }
        }

        // Seed the Nodes preset as the default active layout when none has
        // been chosen yet. Vibekit's ActiveLayoutPrefs defaults to empty
        // (no app-level opinion); oomfi's opinion is "start on Nodes".
        if (activeSection.Value.Length == 0)
            activeSection.Value = NodesLayoutName;

        if (seededLayouts.Count > 0 || activeSection.Value != activeBefore)
        {
            _log.TraceEvent("prefs.layout.migrate",
                $"seeded=[{string.Join(",", seededLayouts)}] " +
                $"active_before={activeBefore} active_after={activeSection.Value} " +
                $"count={presetsSection.Items.Count}");
        }

        return (presetsSection, activeSection);
    }
}
