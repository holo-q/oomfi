// Port of oomfi/windows/nodes/node_editor_window.py -- the central node graph
// editing window. Wraps Vibekit.Nodes.NodeEditorWidget with an oomfi-specific
// toolbar, palette sidebar, and ComfyUI render delegate. The Python class name
// was `NodesWindow` and every consumer in OomfiApp / AppWindowSet / the layout
// registry references it by that exact name, so we keep it as NodesWindow.cs
// (one class, one file, filename = classname) even though the source module
// was named node_editor_window.py.

using Vibekit.Platform.Undo;

namespace Oomfi;

/// <summary>
/// Nodes window -- hosts vibekit's NodeEditorWidget + node palette sidebar.
///
/// The central node graph editing window. Contains:
///   - A <see cref="NodeEditorWidget"/> that renders the interactive node graph
///   - A collapsible sidebar with node palette (category tree + fuzzy search)
///   - Canvas-chrome routing for the shared top toolbar actor and queue placement
///
/// Multi-tab support:
///   A single NodeEditorWidget is reused across workflow tabs. On tab switch
///   the outgoing camera/selection is stashed as an <see cref="EditorSessionState"/>,
///   the model is swapped (rebuilding the editor context), and the incoming
///   state is restored. Tab state survives layout bounces and process restarts.
///
/// Closing the docked Nodes window as part of a layout switch is not teardown.
/// The widget stays alive so bouncing between Bench and Nodes preserves editor
/// identity, camera, and selection instead of coming back amnesiac and
/// pretending the app is "waiting for server connection".
///
/// Lifecycle:
///   1. <see cref="OomfiApp"/> creates <c>new NodesWindow(this)</c>
///   2. App bootstraps workflow tabs immediately, even before registry hydrate
///   3. App calls <see cref="ActivateTab"/> for each workflow tab
///   4. Each frame: <see cref="GuiInside"/> renders gizmo button + toolbar + widget
///   5. <see cref="Destroy"/> cleans up editor contexts only on true teardown
///
/// TODO[integration]: Several collaborators still live in Python and are shelled
/// here as <c>object?</c> with preserved method signatures so the consumer
/// surface (OomfiApp, AppWindowSet) compiles. Real bindings arrive when
/// Vibekit.Canvas.CanvasWindowBase, UndoStack host-side wiring, PaletteProvider,
/// GizmoManager, and the workspace tab bridge land.
/// </summary>
public sealed class NodesWindow : BaseWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.nodes.editor");

    // Palette sidebar width -- wide enough for long ComfyUI node names
    // like 'KSamplerAdvanced' without truncation.
    private const float PaletteWidth = 230.0f;

    // --- Editor widget + per-tab state --------------------------------------
    // Python `_widget` lives here. Single reusable widget across tabs; on tab
    // switch the outgoing session state is stashed and the incoming one is
    // restored. This is what makes workspace hopping non-amnesiac.
    private NodeEditorWidget? _widget;
    private string _activeTabId = "";
    private readonly Dictionary<string, EditorSessionState> _tabSessions = new();

    // --- Palette sidebar state ----------------------------------------------
    private string _searchText = "";
    private bool _showPalette = true;
    private CategoryNode? _catTree;

    // --- Render delegate + font source --------------------------------------
    // `_delegate` is the ComfyUI-aware render delegate wired by OomfiApp.
    // Typed on the INodeRenderDelegate interface (not the abstract base)
    // because Oomfi.Platform.ComfyNodeRenderDelegate is a lean implementer
    // (like ComfyParityDelegate) that doesn't inherit NodeRenderDelegate.
    // `_fontSource` is injected so the widget can share the app's font atlas.
    private INodeRenderDelegate? _delegate;
    private object? _fontSource;

    // --- Layout-owned overrides ---------------------------------------------
    // Layout preset owns workspace-scoped editor camera/session overrides,
    // while app-session tab state remains the restart fallback.
    private readonly Dictionary<string, EditorSessionState> _layoutEditorSessions = new();

    // --- Node rename dialog binding -----------------------------------------
    // TODO[integration]: DialogWindow + NodeGraphBase.SetNodeTitle hook.
    private (object Model, string NodeId, string CurrentTitle)? _pendingNodeRename;

    /// <summary>
    /// Gallery drag-to-load callback -- wired by OomfiApp to load a workflow
    /// from a PNG file dropped onto the canvas. The int argument is the
    /// gallery drag id; OomfiApp resolves it to a filesystem path.
    /// </summary>
    public Action<int>? OnGalleryDrop { get; set; }

    public NodesWindow(object app) : base(app, "Nodes")
    {
    }

    // ── Tab management — single reusable widget, state stashed per tab ─────

    /// <summary>
    /// The active editor widget, or null if no tab has been activated yet.
    /// Consumers (<see cref="AppWindowSet"/>) read <see cref="NodeEditorWidget.SelectedNodes"/>
    /// and <see cref="NodeEditorWidget.ExecutingNodes"/> through this.
    /// </summary>
    public NodeEditorWidget? ActiveWidget => _widget;

    /// <summary>
    /// Per-tab widget surrogate map — the C# port uses a single reusable
    /// widget with stashed per-tab session state, but downstream tracing
    /// code (OomfiApp.RebindNodeRenderDelegate) still wants a dict-like
    /// Count so the event log keeps its "editor_tabs=N" field. We expose
    /// the tab-session dict under the Python name <c>_widgets</c> → Widgets.
    /// </summary>
    public IReadOnlyDictionary<string, EditorSessionState> Widgets => _tabSessions;

    public bool ShowPalette => _showPalette;
    public void SetPaletteVisible(bool value) => _showPalette = value;

    /// <summary>
    /// Current font source for node labels; setting this also pushes into the
    /// live widget so hot theme swaps land immediately.
    /// </summary>
    public object? FontSource
    {
        get => _fontSource;
        set
        {
            _fontSource = value;
            // TODO[integration]: NodeEditorWidget.FontSource setter once the
            // widget exposes it.
        }
    }

    /// <summary>
    /// Switch to (or create) the editor widget for a workflow tab.
    ///
    /// On tab switch the outgoing camera/selection is stashed, the model is
    /// swapped (rebuilding the editor context), and the incoming state is
    /// restored. <paramref name="restoreState"/> suppresses the first-frame
    /// fit-to-content so the camera lands where it was.
    ///
    /// Restore-state precedence: layout-scoped override (workspace-specific
    /// camera) > stashed session (same-process tab hop) > caller-supplied arg
    /// (typically the app-session durable state on cold start).
    /// </summary>
    public void ActivateTab(
        string tabId,
        WorkflowGraph model,
        INodeRenderDelegate? @delegate = null,
        UndoStack? undo = null,
        EditorSessionState? restoreState = null)
    {
        if (@delegate is not null)
            _delegate = @delegate;

        var prevTabId = string.IsNullOrEmpty(_activeTabId) ? null : _activeTabId;

        // Resolve restore state: layout override > stashed session > caller arg
        EditorSessionState? rState;
        string rSrc;
        if (_layoutEditorSessions.TryGetValue(tabId, out var layoutState))
        {
            rState = layoutState;
            rSrc = "layout_window";
        }
        else if (_tabSessions.Remove(tabId, out var stashed))
        {
            rState = stashed;
            rSrc = "stashed";
        }
        else
        {
            rState = restoreState;
            rSrc = "session_tab";
        }

        var created = false;
        var modelReplaced = false;
        if (_widget is null)
        {
            // Vibekit's NodeEditorWidget ctor is
            // (editorId, model, renderDelegate?, settingsFile, undo?, fontSource?).
            // The editor id scopes per-instance palette window ids etc; we
            // anchor it to the tab so multi-tab hot-reload diagnostics stay
            // legible in traces.
            _widget = new NodeEditorWidget(
                editorId: $"oomfi.nodes.{tabId}",
                model: model,
                renderDelegate: _delegate,
                undo: undo,
                fontSource: _fontSource);
            created = true;
        }
        else
        {
            if (!string.IsNullOrEmpty(_activeTabId) && _activeTabId != tabId)
            {
                // TODO[integration]: _widget.SnapshotState() — stash outgoing.
                // _tabSessions[_activeTabId] = _widget.SnapshotState();
            }
            // TODO[integration]: _widget.Model / .Undo / .Delegate setters.
            // if (!ReferenceEquals(_widget.Model, model)) { _widget.Model = model; modelReplaced = true; }
            // _widget.Undo = undo;
            // if (_delegate is not null) _widget.Delegate = _delegate;
        }

        if ((created || modelReplaced) && rState is not null)
        {
            // TODO[integration]: _widget.RestoreState(rState);
        }

        _activeTabId = tabId;
        _catTree = BuildCategoryTree(model);

        _trace.TraceEvent(
            "workspace.tab",
            $"from={prevTabId ?? "none"} to={tabId} created={created} " +
            $"model_replaced={modelReplaced} restored={rState is not null} " +
            $"restore_source={(rState is not null ? rSrc : "none")}");
    }

    /// <summary>
    /// Legacy single-model setter — delegates to the active tab. The Python
    /// code keeps this as a compatibility path; host-side callers should
    /// prefer <see cref="ActivateTab"/>.
    /// </summary>
    public void SetModel(WorkflowGraph model, INodeRenderDelegate? @delegate = null, UndoStack? undo = null)
    {
        var tabId = string.IsNullOrEmpty(_activeTabId) ? "_default" : _activeTabId;
        ActivateTab(tabId, model, @delegate, undo);
    }

    /// <summary>
    /// Remove stashed state for a closed tab; destroy the widget if the closed
    /// tab was the active one. Called by <see cref="AppWindowSet.CloseEditorTab"/>.
    /// </summary>
    public void CloseTab(string tabId)
    {
        _tabSessions.Remove(tabId);
        _layoutEditorSessions.Remove(tabId);
        if (_activeTabId == tabId)
        {
            // TODO[integration]: _widget?.Destroy();
            _widget = null;
            _activeTabId = "";
        }
        _trace.TraceEvent("workflow.tab.closed", $"tab={tabId}");
    }

    /// <summary>Push a refreshed render delegate to the live widget.</summary>
    public void RebindDelegate(INodeRenderDelegate? @delegate)
    {
        _delegate = @delegate;
        // TODO[integration]: _widget.Delegate = @delegate once the setter lands.
        _trace.TraceEvent(
            "workflow.window.delegate_rebound",
            $"delegate_type={@delegate?.GetType().Name ?? "null"} active_tab={_activeTabId}");
    }

    /// <summary>
    /// Capture per-tab editor state for durable app-session persistence. The
    /// active tab's state is snapshotted live; inactive tabs return their
    /// previously-stashed state.
    /// </summary>
    public IReadOnlyDictionary<string, EditorSessionState> CaptureTabStates()
    {
        var states = new Dictionary<string, EditorSessionState>(_tabSessions);
        if (_widget is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            // TODO[integration]: states[_activeTabId] = _widget.SnapshotState();
        }
        return states;
    }

    // ── Canvas gizmo binding — used by OomfiApp.BindEditorGizmos ───────────

    /// <summary>
    /// Bind a named canvas gizmo if it exposes a bind(...) seam. Used by
    /// <see cref="OomfiApp"/> to wire the runner / queue / node-tools floating
    /// gizmos into the shared canvas chrome actor.
    /// </summary>
    public bool BindCanvasGizmo(string gizmoId, params object[] args)
    {
        _ = gizmoId;
        _ = args;
        // TODO[integration]: CanvasWindowBase.gizmo_mgr._gizmos[gizmoId].bind(*args)
        return false;
    }

    /// <summary>
    /// Return the window-owned routing contract for canvas chrome (top-toolbar
    /// mode + queue placement). Read by OomfiApp during editor rewiring to
    /// trace where the shared toolbar actor is currently routed.
    /// </summary>
    public CanvasChromeRouting GetCanvasChromeRouting()
    {
        // TODO[integration]: OomfiApp.DecodeLayoutWindowConfig bridge; for now
        // return the defaults so the rewire-trace line has real enum values.
        return new CanvasChromeRouting(TopToolbarMode.Floating, QueuePlacement.Card);
    }

    // ── GUI ────────────────────────────────────────────────────────────────

    public override void GuiInside()
    {
        // TODO[integration]: full port needs:
        //   - CanvasWindowBase.gui_gizmo_button()
        //   - _gui_settings_button() + _gui_canvas_transform_button()
        //   - top-toolbar routing via CanvasChromeRouting
        //   - palette sidebar (_gui_palette) + editor canvas (_gui_editor_canvas)
        //   - gallery drop target invisible button
        //   - floating gizmo host deferred to GuiAfterWindow()
        ImGui.TextDisabled("NodesWindow -- editor canvas pending integration.");
    }

    // ── Palette category tree ──────────────────────────────────────────────

    /// <summary>
    /// Build a nested category tree from the model's type catalog.
    ///
    /// Each <see cref="NodeTypeDef"/> is placed under its category path.
    /// Categories like 'sampling/custom' create nested nodes: sampling > custom.
    /// Types with empty category land at the root.
    /// </summary>
    private static CategoryNode BuildCategoryTree(WorkflowGraph model)
    {
        var root = new CategoryNode();
        // TODO[integration]: iterate model.GetAllTypes() once NodeGraphBase
        // exposes the type catalog accessor on the C# side. The Python code
        // reads tdef.category and splits on '/'.
        _ = model;
        return root;
    }

    /// <summary>
    /// Recursive tree node for organizing categories.
    ///
    /// ComfyUI categories use '/' as separator (e.g. 'image/transform').
    /// This builds a tree so the palette shows nested tree_node() menus
    /// rather than a flat list of hundreds of categories.
    /// </summary>
    public sealed class CategoryNode
    {
        public Dictionary<string, CategoryNode> Children { get; } = new();
        public List<NodeTypeDef> Types { get; } = new();
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────

    /// <summary>Layout-close is not teardown; widget survives workspace hops.</summary>
    public void GuiClosed()
    {
        _trace.TraceEvent(
            "nodes.window.closed",
            $"active_tab={_activeTabId} has_widget={_widget is not null} palette={_showPalette}");
    }

    /// <summary>Rebind the app's active workflow when the window comes back.</summary>
    public void GuiOpened()
    {
        _trace.TraceEvent(
            "nodes.window.opened",
            $"active_tab={_activeTabId} has_widget={_widget is not null} palette={_showPalette}");
        // TODO[integration]: _ensure_active_widget(reason="window_open")
    }

    /// <summary>Explicit teardown -- call on app exit.</summary>
    public void Destroy()
    {
        // TODO[integration]: _widget?.Destroy();
        _widget = null;
        _tabSessions.Clear();
        _activeTabId = "";
    }
}

/// <summary>
/// Typed layout-owned state for the nodes window. The layout preset owns
/// workspace-scoped editor camera/session overrides, while app-session tab
/// state remains the restart fallback.
/// </summary>
public sealed record NodesWindowLayoutState(
    bool ShowPalette = true,
    IReadOnlyDictionary<string, EditorSessionState>? EditorSessions = null);
