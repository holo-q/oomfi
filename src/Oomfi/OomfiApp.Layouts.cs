using System.Text.Json.Nodes;

using Oomfi.Widgets;
using Oomfi.Windows;
using Oomfi.Windows.Gallery;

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

public partial class OomfiApp {
    // ════════════════════════════════════════════════════════════════════
    // Constants
    // ════════════════════════════════════════════════════════════════════

    public const  string NODES_LAYOUT_NAME = "Nodes";
    public const  string BENCH_LAYOUT_NAME = "Bench";
    private const string NODES_WINDOW_NAME = "Nodes";

    /// <summary>Window-type → persisted layout name mapping.</summary>
    private static readonly Dictionary<Type, string> _layoutWindowNames = new() {
        [typeof(BenchWindow)]       = "Bench",
        [typeof(ConsoleWindow)]     = "Console",
        [typeof(DrawerWindow)]      = "Drawer",
        [typeof(GalleryWindow)]     = "Gallery",
        [typeof(HistoryWindow)]     = "History",
        [typeof(NodesWindow)]       = NODES_WINDOW_NAME,
        [typeof(PreferencesWindow)] = "Preferences",
        [typeof(PreviewWindow)]     = "Preview",
        [typeof(PropertiesWindow)]  = "Properties",
        [typeof(QueueWindow)]       = "Queue"
    };

    private readonly record struct LayoutWindow(Type Type) {
        public string Name => WindowName(Type);
    }

    private readonly record struct LayoutWindowConfig(LayoutWindow Window, JsonObject Config) {
        public string WindowName => Window.Name;
    }

    private static string WindowName(Type type) =>
        _layoutWindowNames.TryGetValue(type, out string? name) ? name : type.Name;

    private static LayoutWindowConfig Config<TWindow>(JsonObject config) =>
        new(new LayoutWindow(typeof(TWindow)), config);

    private static Dictionary<string, JsonObject> WindowConfig(params LayoutWindowConfig[] config) {
        Dictionary<string, JsonObject> result = new();
        foreach (LayoutWindowConfig entry in config)
            result[entry.WindowName] = CloneJsonObject(entry.Config);
        return result;
    }

    private static JsonObject CloneJsonObject(JsonObject obj) => (JsonObject)obj.DeepClone();

    // ════════════════════════════════════════════════════════════════════
    // Config factory helpers
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Built-in per-layout Gallery behavior defaults.
    ///
    /// The same Gallery window serves two different worlds:
    /// filesystem browsing in the classic Nodes layout, and workflow-scoped
    /// artifact history in Bench. These defaults belong to the layout preset,
    /// not global prefs, so switching workspace changes the Gallery's intent
    /// too.
    ///
    /// Keys come from <c>nameof(GalleryWindow.State.X)</c> so the JSON keys
    /// track the field names automatically — same pattern as
    /// <see cref="HistoryConfig"/>. SectionSerializer emits public fields by
    /// their declared name, so a rename here flows through encode/decode
    /// without a separate string table.
    /// </summary>
    private static JsonObject GalleryConfig(
        string mode,
        string presentation,
        string primaryAction,
        string shiftAction,
        bool loadEmbeddedWorkflowOnClick,
        string historyScope = "active_workflow") =>
        new() {
            [nameof(GalleryWindow.State.mode)]                        = mode,
            [nameof(GalleryWindow.State.presentation)]                = presentation,
            [nameof(GalleryWindow.State.primaryAction)]               = primaryAction,
            [nameof(GalleryWindow.State.shiftAction)]                 = shiftAction,
            [nameof(GalleryWindow.State.loadEmbeddedWorkflowOnClick)] = loadEmbeddedWorkflowOnClick,
            [nameof(GalleryWindow.State.historyScope)]                = historyScope
        };

    /// <summary>
    /// Built-in per-layout Drawer presentation defaults.
    /// Bench's linear workflow presentation needs a small amount of chrome
    /// state that belongs to the workspace, not the global app. Seed it
    /// here so the Drawer gear menu persists through the existing layout
    /// config system instead of becoming another one-off prefs channel.
    /// </summary>
    private static JsonObject DrawerConfig(bool showNodeMeta) =>
        new() {
            // Keys match DrawerWindowConfig property names so SectionSerializer
            // reflection picks them up at restore time.
            [nameof(DrawerWindowConfig.ShowNodeMeta)] = showNodeMeta
        };

    /// <summary>
    /// Built-in per-layout History window defaults. History is now
    /// global-first, but scope and presentation still belong to the active
    /// workspace. Nodes benefits from a denser table, while Bench wants
    /// a more visual strip/grid panel nearby.
    /// </summary>
    private static JsonObject HistoryConfig(
        string scope,
        string presentation,
        string primaryAction = HistoryUi.SELECT_ARTIFACT_ACTION,
        string shiftAction = "show_on_bench") =>
        new() {
            [nameof(HistoryWindow.State.scope)]         = scope,
            [nameof(HistoryWindow.State.presentation)]  = presentation,
            [nameof(HistoryWindow.State.primaryAction)] = primaryAction,
            [nameof(HistoryWindow.State.shiftAction)]   = shiftAction
        };

    // ════════════════════════════════════════════════════════════════════
    // Built-in layout blueprints
    // ════════════════════════════════════════════════════════════════════

    private static List<string> Windows(params Type[] types) =>
        types.Select(WindowName).ToList();

    private static readonly LayoutBlueprint _nodesLayoutBlueprint = new(
        openWindows: Windows(typeof(NodesWindow)),
        panels: [
            new LayoutPanelBlueprint(
                "inspect",
                DockSide.Right,
                0.33f,
                Windows(
                    typeof(PropertiesWindow),
                    typeof(PreviewWindow),
                    typeof(HistoryWindow),
                    typeof(GalleryWindow),
                    typeof(QueueWindow),
                    typeof(ConsoleWindow),
                    typeof(PreferencesWindow)))
        ],
        windowConfig: WindowConfig(
            Config<DrawerWindow>(DrawerConfig(false)),
            Config<HistoryWindow>(HistoryConfig(
                "workflow",
                "table",
                HistoryUi.SELECT_ARTIFACT_ACTION,
                "show_on_bench")),
            Config<GalleryWindow>(GalleryConfig(
                "filesystem",
                "grid",
                "load_embedded_workflow_or_select",
                "lightbox",
                true,
                "active_workflow"))));

    private static readonly LayoutBlueprint _benchLayoutBlueprint = new(
        openWindows: Windows(
            typeof(DrawerWindow),
            typeof(BenchWindow),
            typeof(GalleryWindow),
            typeof(HistoryWindow)),
        root: new LayoutSplitBlueprint(
            "bench_shell",
            DockSide.Left,
            new LayoutPanelBlueprint(
                "drawer",
                DockSide.Left,
                0.24f,
                Windows(typeof(DrawerWindow))),
            new LayoutSplitBlueprint(
                "bench_main",
                DockSide.Down,
                new LayoutPanelBlueprint(
                    "history",
                    DockSide.Down,
                    0.24f,
                    Windows(typeof(HistoryWindow), typeof(GalleryWindow))),
                new LayoutPanelBlueprint(
                    "bench",
                    DockSide.Main,
                    windows: Windows(typeof(BenchWindow))),
                0.24f),
            0.24f),
        windowConfig: WindowConfig(
            Config<DrawerWindow>(DrawerConfig(false)),
            Config<HistoryWindow>(HistoryConfig(
                "global",
                "table",
                HistoryUi.SELECT_ARTIFACT_ACTION,
                "show_on_bench")),
            Config<GalleryWindow>(GalleryConfig(
                "history",
                "strip",
                HistoryUi.SELECT_ARTIFACT_ACTION,
                "lightbox",
                false,
                "global"))));

    private static IReadOnlyList<string> NodesLayoutWindows { get; } =
        _nodesLayoutBlueprint.openWindows;

    private static IReadOnlyList<string> BenchLayoutWindows { get; } =
        _benchLayoutBlueprint.openWindows;

    public static IReadOnlyDictionary<string, LayoutBlueprint> BuiltinLayoutBlueprints { get; } =
        new Dictionary<string, LayoutBlueprint> {
            [NODES_LAYOUT_NAME] = _nodesLayoutBlueprint,
            [BENCH_LAYOUT_NAME] = _benchLayoutBlueprint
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
        ActiveLayoutPrefs activeSection) {
        List<string> seededLayouts = new();
        string       activeBefore  = activeSection.Value;

        Dictionary<string, LayoutPreset> presetsByName = presetsSection.Items
            .ToDictionary(p => p.name, p => p);

        foreach ((string name, LayoutBlueprint blueprint) in BuiltinLayoutBlueprints) {
            if (!presetsByName.TryGetValue(name, out LayoutPreset? preset)) {
                seededLayouts.Add(name);
                preset = new LayoutPreset {
                    name    = name,
                    iniData = string.Empty,
                    openWindows = (name == NODES_LAYOUT_NAME
                        ? NodesLayoutWindows
                        : BenchLayoutWindows).ToList(),
                    windowConfig = blueprint.windowConfig.ToDictionary(
                        kv => kv.Key,
                        kv => CloneJsonObject(kv.Value)),
                    isBuiltin    = true
                };
                presetsSection.Items.Add(preset);
                presetsByName[name] = preset;
                continue;
            }

            if (!preset.isBuiltin) continue;
            if (preset.iniData.Length == 0 && preset.openWindows.Count == 0) {
                preset.openWindows = (name == NODES_LAYOUT_NAME
                    ? NodesLayoutWindows
                    : BenchLayoutWindows).ToList();
            }
            foreach ((string windowName, JsonObject config) in blueprint.windowConfig) {
                if (!preset.windowConfig.TryGetValue(windowName, out JsonObject? current)) {
                    preset.windowConfig[windowName] = CloneJsonObject(config);
                    continue;
                }
                foreach ((string key, JsonNode? value) in config) {
                    if (!current.ContainsKey(key))
                        current[key] = value?.DeepClone();
                }
            }
        }

        // Seed the Nodes preset as the default active layout when none has
        // been chosen yet. Vibekit's ActiveLayoutPrefs defaults to empty
        // (no app-level opinion); oomfi's opinion is "start on Nodes".
        if (activeSection.Value.Length == 0)
            activeSection.Value = NODES_LAYOUT_NAME;

        if (seededLayouts.Count > 0 || activeSection.Value != activeBefore) {
            _log.TraceEvent("prefs.layout.migrate",
                $"seeded=[{string.Join(",", seededLayouts)}] " +
                $"active_before={activeBefore} active_after={activeSection.Value} " +
                $"count={presetsSection.Items.Count}");
        }

        return (presetsSection, activeSection);
    }
}
