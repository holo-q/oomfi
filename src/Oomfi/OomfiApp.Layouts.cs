using Vibekit.Platform.Layout;
using Vibekit.Tracing;
using DockSide = Vibekit.Core.DockSide;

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

    public const string NodesLayoutName = "Nodes";
    public const string BenchLayoutName = "Bench";
    const string NodesWindowName = "Nodes";

    /// <summary>
    /// Window-type → persisted layout name mapping. The Python source keys
    /// this by `type` objects; in C# we key by `Type` with the same name
    /// value.
    /// </summary>
    static readonly Dictionary<Type, string> _layoutWindowNames = new()
    {
        [typeof(BenchWindow)] = "Bench",
        [typeof(ConsoleWindow)] = "Console",
        [typeof(DrawerWindow)] = "Drawer",
        [typeof(GalleryWindow)] = "Gallery",
        [typeof(HistoryWindow)] = "History",
        [typeof(NodesWindow)] = NodesWindowName,
        [typeof(PreferencesWindow)] = "Preferences",
        [typeof(PreviewWindow)] = "Preview",
        [typeof(PropertiesWindow)] = "Properties",
        [typeof(QueueWindow)] = "Queue",
    };

    static string GetLayoutWindowName(object @ref)
    {
        if (@ref is string s) return s;
        if (@ref is Type t)
            return _layoutWindowNames.TryGetValue(t, out var n) ? n : t.Name;
        return @ref.ToString() ?? "";
    }

    static Dictionary<string, Dictionary<string, object>> GetLayoutWindowConfig(
        Dictionary<object, Dictionary<string, object>> config)
    {
        var result = new Dictionary<string, Dictionary<string, object>>();
        foreach (var (@ref, value) in config)
            result[GetLayoutWindowName(@ref)] = new Dictionary<string, object>(value);
        return result;
    }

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
    static Dictionary<string, object> MkGalleryLayoutConfig(
        string mode,
        string presentation,
        string primaryAction,
        string shiftAction,
        bool loadEmbeddedWorkflowOnClick,
        string historyScope = "active_workflow") => new()
    {
        ["mode"] = mode,
        ["presentation"] = presentation,
        ["primary_action"] = primaryAction,
        ["shift_action"] = shiftAction,
        ["load_embedded_workflow_on_click"] = loadEmbeddedWorkflowOnClick,
        ["history_scope"] = historyScope,
    };

    /// <summary>
    /// Built-in per-layout Drawer presentation defaults.
    /// Bench's linear workflow surface needs a small amount of chrome
    /// state that belongs to the workspace, not the global app. Seed it
    /// here so the Drawer gear menu persists through the existing layout
    /// config system instead of becoming another one-off prefs channel.
    /// </summary>
    static Dictionary<string, object> MkDrawerLayoutConfig(bool showNodeMeta) => new()
    {
        ["show_node_meta"] = showNodeMeta,
    };

    /// <summary>
    /// Built-in per-layout History window defaults. History is now
    /// global-first, but scope and presentation still belong to the active
    /// workspace. Nodes benefits from a denser table, while Bench wants
    /// a more visual strip/grid surface nearby.
    /// </summary>
    static Dictionary<string, object> MkHistoryLayoutConfig(
        string scope,
        string presentation,
        string primaryAction = "select_output",
        string shiftAction = "show_on_bench") => new()
    {
        ["scope"] = scope,
        ["presentation"] = presentation,
        ["primary_action"] = primaryAction,
        ["shift_action"] = shiftAction,
    };

    // ════════════════════════════════════════════════════════════════════
    // Built-in layout blueprints
    // ════════════════════════════════════════════════════════════════════

    static readonly LayoutBlueprint _nodesLayoutBlueprint = new(
        OpenWindows: [typeof(NodesWindow)],
        Panels: [
            new LayoutPanelBlueprint(
                PanelId: "inspect",
                Direction: DockSide.Right,
                Ratio: 0.33f,
                Windows: [
                    typeof(PropertiesWindow),
                    typeof(PreviewWindow),
                    typeof(HistoryWindow),
                    typeof(GalleryWindow),
                    typeof(QueueWindow),
                    typeof(ConsoleWindow),
                    typeof(PreferencesWindow),
                ]),
        ],
        Root: null,
        WindowConfig: new Dictionary<object, Dictionary<string, object>>
        {
            [typeof(DrawerWindow)] = MkDrawerLayoutConfig(showNodeMeta: false),
            [typeof(HistoryWindow)] = MkHistoryLayoutConfig(
                scope: "workflow",
                presentation: "table",
                primaryAction: "select_output",
                shiftAction: "show_on_bench"),
            [typeof(GalleryWindow)] = MkGalleryLayoutConfig(
                mode: "filesystem",
                presentation: "grid",
                primaryAction: "load_embedded_workflow_or_select",
                shiftAction: "lightbox",
                loadEmbeddedWorkflowOnClick: true,
                historyScope: "active_workflow"),
        });

    static readonly LayoutBlueprint _benchLayoutBlueprint = new(
        OpenWindows: [
            typeof(DrawerWindow),
            typeof(BenchWindow),
            typeof(GalleryWindow),
            typeof(HistoryWindow),
        ],
        Panels: [],
        Root: new LayoutSplitBlueprint(
            Direction: DockSide.Left,
            Ratio: 0.24f,
            SplitId: "bench_shell",
            AtDir: new LayoutPanelBlueprint(
                PanelId: "drawer",
                Direction: DockSide.Left,
                Ratio: 0.24f,
                Windows: [typeof(DrawerWindow)]),
            Opposite: new LayoutSplitBlueprint(
                Direction: DockSide.Down,
                Ratio: 0.24f,
                SplitId: "bench_main",
                AtDir: new LayoutPanelBlueprint(
                    PanelId: "history",
                    Direction: DockSide.Down,
                    Ratio: 0.24f,
                    Windows: [typeof(HistoryWindow), typeof(GalleryWindow)]),
                Opposite: new LayoutPanelBlueprint(
                    PanelId: "bench",
                    Direction: DockSide.Main,
                    Windows: [typeof(BenchWindow)]))),
        WindowConfig: new Dictionary<object, Dictionary<string, object>>
        {
            [typeof(DrawerWindow)] = MkDrawerLayoutConfig(showNodeMeta: false),
            [typeof(HistoryWindow)] = MkHistoryLayoutConfig(
                scope: "global",
                presentation: "table",
                primaryAction: "select_output",
                shiftAction: "show_on_bench"),
            [typeof(GalleryWindow)] = MkGalleryLayoutConfig(
                mode: "history",
                presentation: "strip",
                primaryAction: "select_output",
                shiftAction: "lightbox",
                loadEmbeddedWorkflowOnClick: false,
                historyScope: "global"),
        });

    static IReadOnlyList<string> NodesLayoutWindows { get; } =
        _nodesLayoutBlueprint.OpenWindows.Select(t => GetLayoutWindowName(t)).ToList();
    static IReadOnlyList<string> BenchLayoutWindows { get; } =
        _benchLayoutBlueprint.OpenWindows.Select(t => GetLayoutWindowName(t)).ToList();

    public static IReadOnlyDictionary<string, LayoutBlueprint> BuiltinLayoutBlueprints { get; } =
        new Dictionary<string, LayoutBlueprint>
        {
            [NodesLayoutName] = _nodesLayoutBlueprint,
            [BenchLayoutName] = _benchLayoutBlueprint,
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
    static (LayoutPresetsPrefs, ActiveLayoutPrefs) MigrateLayoutPrefs(
        LayoutPresetsPrefs presetsSection,
        ActiveLayoutPrefs activeSection)
    {
        var seededLayouts = new List<string>();
        var activeBefore = activeSection.Value;

        var presetsByName = presetsSection.Items
            .ToDictionary(p => p.Name, p => p);

        foreach (var (name, blueprint) in BuiltinLayoutBlueprints)
        {
            if (!presetsByName.TryGetValue(name, out var preset))
            {
                seededLayouts.Add(name);
                preset = new LayoutPreset(
                    Name: name,
                    IniData: "",
                    OpenWindows: (name == NodesLayoutName
                        ? NodesLayoutWindows
                        : BenchLayoutWindows).ToList(),
                    WindowConfig: GetLayoutWindowConfig(blueprint.WindowConfig),
                    IsBuiltin: true);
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
            foreach (var (windowName, config) in GetLayoutWindowConfig(blueprint.WindowConfig))
            {
                if (!preset.WindowConfig.TryGetValue(windowName, out var current))
                {
                    preset.WindowConfig[windowName] = new Dictionary<string, object>(config);
                    continue;
                }
                foreach (var (key, value) in config)
                {
                    if (!current.ContainsKey(key))
                        current[key] = value;
                }
            }
        }

        if (activeSection.Value.Length == 0)
            activeSection.Value = NodesLayoutName;

        if (seededLayouts.Count > 0 || activeSection.Value != activeBefore)
        {
            _trace.TraceEvent("prefs.layout.migrate",
                $"seeded=[{string.Join(",", seededLayouts)}] " +
                $"active_before={activeBefore} active_after={activeSection.Value} " +
                $"count={presetsSection.Items.Count}");
        }

        return (presetsSection, activeSection);
    }
}
