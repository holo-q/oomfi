// Port of oomfi/windows/nodes/node_editor_window.py -- the central node graph
// editing window. Wraps Vibekit.Nodes.NodeEditorWidget with an oomfi-specific
// toolbar, palette sidebar, and ComfyUI render delegate. The Python class name
// was `NodesWindow` and every consumer in OomfiApp / AppWindowSet / the layout
// registry references it by that exact name, so we keep it as NodesWindow.cs
// (one class, one file, filename = classname) even though the source module
// was named node_editor_window.py.

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Vibekit.Canvas;
using Vibekit.Platform.Undo;
using Vibekit.Platform.Render;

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
///   4. Each frame: <see cref="GUI_Inside"/> renders gizmo button + toolbar + widget
///   5. <see cref="Destroy"/> cleans up editor contexts only on true teardown
///
/// Remaining integration boundaries stay explicit: host-side layout config,
/// window-owned gizmo actors, undo wiring, and workspace tabs are bridged
/// through narrow typed methods on this window instead of leaking Python-era
/// manager internals back into OomfiApp.
/// </summary>
public sealed class NodesWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _trace       = TraceLogger.Get("oomfi.nodes.editor");
    private static readonly TraceLogger _windowTrace = TraceLogger.Get("oomfi.nodes.editor.window");

    private static readonly IReadOnlyDictionary<string, float> windowEditorTraceThresholds =
        new Dictionary<string, float>
        {
            ["nodes.editor"]         = 20.0f,
            ["nodes.editor.toolbar"] = 4.0f,
            ["nodes.editor.prefs"]   = 4.0f,
            ["nodes.editor.palette"] = 6.0f,
            ["nodes.editor.canvas"]  = 20.0f
        };

    // Palette sidebar width -- wide enough for long ComfyUI node names
    // like 'KSamplerAdvanced' without truncation.
    private const float PALETTE_WIDTH = 230.0f;

    // --- Editor widget + per-tab state --------------------------------------
    // Python `_widget` lives here. Single reusable widget across tabs; on tab
    // switch the outgoing session state is stashed and the incoming one is
    // restored. This is what makes workspace hopping non-amnesiac.
    private          NodeEditorWidget?                      _widget;
    private          string                                 _activeTabId = "";
    private readonly Dictionary<string, EditorSessionState> _tabSessions = new();

    // --- Palette sidebar state ----------------------------------------------
    private string        _searchText  = "";
    private bool          _showPalette = true;
    private CategoryNode? _catTree;

    // --- Render delegate + font source --------------------------------------
    // `_delegate` is the ComfyUI-aware render delegate wired by OomfiApp.
    // Typed on the INodeRenderDelegate interface (not the abstract base)
    // because Oomfi.Platform.ComfyNodeRenderDelegate is a lean implementer
    // (like ComfyParityDelegate) that doesn't inherit NodeRenderDelegate.
    // `_fontSource` is injected so the widget can share the app's font atlas.
    private INodeRenderDelegate? _delegate;
    private INodeFontSource?     _fontSource;

    // --- Layout-owned overrides ---------------------------------------------
    // Layout preset owns workspace-scoped editor camera/session overrides,
    // while app-session tab state remains the restart fallback.
    private readonly Dictionary<string, EditorSessionState> _layoutEditorSessions = new();

    // The C# outer window still uses OmfiBaseWindow, not CanvasWindowBase, so
    // the gizmo actor store lives here until the canvas-host bridge lands.
    private readonly Dictionary<string, ICanvasGizmoActor> _canvasGizmos = new()
    {
        [RunnerGizmo.ID] = new RunnerGizmo(),
        ["queue"]        = new QueueGizmo()
    };

    // --- Node rename dialog binding -----------------------------------------
    private (INodeGraph Model, string NodeId, string CurrentTitle)? _pendingNodeRename;
    private NodesWindowLayoutState                                  _layoutState = new();
    private TraceSpanFactory?                                       _windowSpans;
    private GizmoContext?                                           _pendingGizmoCtx;

    /// <summary>
    /// Gallery drag-to-load callback -- wired by OomfiApp to load a workflow
    /// from a PNG file dropped onto the canvas. The int argument is the
    /// gallery drag id; OomfiApp resolves it to a filesystem path.
    /// </summary>
    public Action<int>? OnGalleryDrop { get; set; }

    public override string  Title => "Nodes";
    public override string? Icon  => null;

    public NodesWindow(OomfiApp app) : base(app) { }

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
    public INodeFontSource? FontSource
    {
        get => _fontSource;
        set
        {
            _fontSource = value;
            if (_widget is not null)
                _widget.FontSource = value;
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

        string? prevTabId = string.IsNullOrEmpty(_activeTabId) ? null : _activeTabId;

        // Resolve restore state: layout override > stashed session > caller arg
        EditorSessionState? rState;
        string              rSrc;
        if (_layoutEditorSessions.TryGetValue(tabId, out EditorSessionState? layoutState))
        {
            rState = layoutState;
            rSrc   = "layout_window";
        }
        else if (_tabSessions.Remove(tabId, out EditorSessionState? stashed))
        {
            rState = stashed;
            rSrc   = "stashed";
        }
        else
        {
            rState = restoreState;
            rSrc   = "session_tab";
        }

        bool created       = false;
        bool modelReplaced = false;
        if (_widget is null)
        {
            // Vibekit's NodeEditorWidget ctor is
            // (editorId, model, renderDelegate?, settingsFile, undo?, fontSource?).
            // The editor id scopes per-instance palette window ids etc; we
            // anchor it to the tab so multi-tab hot-reload diagnostics stay
            // legible in traces.
            _widget = new NodeEditorWidget(
                $"oomfi.nodes.{tabId}",
                model,
                _delegate,
                undo: undo,
                fontSource: _fontSource);
            created = true;
        }
        else
        {
            if (!string.IsNullOrEmpty(_activeTabId) && _activeTabId != tabId)
            {
                _tabSessions[_activeTabId] = _widget.SnapshotState();
            }
            if (!ReferenceEquals(_widget.Model, model))
            {
                _widget.Model = model;
                modelReplaced = true;
            }
            _widget.Undo = undo;
            if (_delegate is not null) _widget.Delegate = _delegate;
            _widget.FontSource = _fontSource;
        }

        if ((created || modelReplaced) && rState is not null)
        {
            _widget.RestoreState(rState);
        }

        _activeTabId            = tabId;
        _widget.OnNodeRenameReq = OnNodeRename;
        _widget.OnNodeInfoReq   = OnNodeInfo;
        _catTree                = BuildCategoryTree(model);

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
        string tabId = string.IsNullOrEmpty(_activeTabId) ? "_default" : _activeTabId;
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
            _widget?.Destroy();
            _widget      = null;
            _activeTabId = "";
        }
        _trace.TraceEvent("workflow.tab.closed", $"tab={tabId}");
    }

    /// <summary>Push a refreshed render delegate to the live widget.</summary>
    public void RebindDelegate(INodeRenderDelegate? @delegate)
    {
        _delegate = @delegate;
        if (_widget is not null) _widget.Delegate = @delegate;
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
        Dictionary<string, EditorSessionState> states = new(_tabSessions);
        if (_widget is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            states[_activeTabId] = _widget.SnapshotState();
        }
        return states;
    }

    // ── Canvas gizmo binding — used by OomfiApp.BindEditorGizmos ───────────

    /// <summary>
    /// Bind a named canvas gizmo if it exposes a bind(...) seam. Used by
    /// <see cref="OomfiApp"/> to wire the runner / queue / node-tools floating
    /// gizmos into the shared canvas chrome actor.
    /// </summary>
    public bool BindCanvasGizmo(string gizmoId, object target)
    {
        if (!_canvasGizmos.TryGetValue(gizmoId, out ICanvasGizmoActor? gizmo))
        {
            return false;
        }
        if (gizmo is not IBindableCanvasGizmo bindable) return false;
        bindable.Bind(target);
        return true;
    }

    public ICanvasGizmoActor? CanvasGizmo(string gizmoId) => _canvasGizmos.TryGetValue(gizmoId, out ICanvasGizmoActor? gizmo) ? gizmo : null;

    /// <summary>
    /// Return the window-owned routing contract for canvas chrome (top-toolbar
    /// mode + queue placement). Read by OomfiApp during editor rewiring to
    /// trace where the shared toolbar actor is currently routed.
    /// </summary>
    public CanvasChromeRouting GetCanvasChromeRouting() => new(_layoutState.TopToolbarMode, _layoutState.QueuePlacement);

    public TopToolbarMode GetTopToolbarMode() => GetCanvasChromeRouting().TopToolbarMode;

    public QueuePlacement GetQueuePlacement() => GetCanvasChromeRouting().QueuePlacement;

    public bool UpdateCanvasChromeRouting(TopToolbarMode? mode = null, QueuePlacement? queuePlacement = null)
    {
        CanvasChromeRouting current  = GetCanvasChromeRouting();
        TopToolbarMode      newMode  = mode ?? current.TopToolbarMode;
        QueuePlacement      newQueue = queuePlacement ?? current.QueuePlacement;
        if (newMode == TopToolbarMode.Off && newQueue == QueuePlacement.Toolbar)
            newQueue = QueuePlacement.Card;

        if (newMode == current.TopToolbarMode && newQueue == current.QueuePlacement)
            return false;

        _trace.TraceTransition(
            "nodes.canvas_chrome",
            $"{current.TopToolbarMode}/{current.QueuePlacement}",
            $"{newMode}/{newQueue}");
        _layoutState = _layoutState with
        {
            TopToolbarMode = newMode,
            QueuePlacement = newQueue
        };
        return true;
    }

    private string ToolsLayout() => CanvasChromeRouting.LegacyToolsLayout(GetTopToolbarMode());

    public override JsonObject? CaptureLayoutState()
    {
        IReadOnlyDictionary<string, EditorSessionState> sessions       = CaptureTabStates();
        JsonObject                                      editorSessions = new();
        foreach ((string tabId, EditorSessionState state) in sessions)
            editorSessions[tabId] = JsonSerializer.SerializeToNode(state.ToDict());

        return new JsonObject
        {
            ["show_palette"] = _showPalette,
            ["top_toolbar_mode"] = CanvasChromeRouting.LegacyToolsLayout(_layoutState.TopToolbarMode) == "above"
                ? "inline"
                : CanvasChromeRouting.LegacyToolsLayout(_layoutState.TopToolbarMode),
            ["queue_placement"] = _layoutState.QueuePlacement switch
            {
                QueuePlacement.Toolbar => "toolbar",
                QueuePlacement.Card    => "card",
                QueuePlacement.Off     => "off",
                var _                  => "card"
            },
            ["tools_layout"]    = ToolsLayout(),
            ["editor_sessions"] = editorSessions
        };
    }

    public override ILayoutState? DecodeLayoutState(JsonObject config) => NodesWindowLayoutState.FromConfig(config);

    public override void RestoreLayoutState(ILayoutState? state)
    {
        _layoutState = state as NodesWindowLayoutState ?? new NodesWindowLayoutState();
        _showPalette = _layoutState.ShowPalette;
        _layoutEditorSessions.Clear();
        if (_layoutState.EditorSessions is not null)
            foreach ((string tabId, EditorSessionState session) in _layoutState.EditorSessions)
                _layoutEditorSessions[tabId] = session;
        if (_widget is not null &&
            !string.IsNullOrEmpty(_activeTabId) &&
            _layoutEditorSessions.TryGetValue(_activeTabId, out EditorSessionState? activeState))
            _widget.RestoreState(activeState);
        _trace.TraceEvent(
            "nodes.layout.restore",
            $"show_palette={_showPalette} tabs={_layoutEditorSessions.Count} " +
            $"active_tab={_activeTabId} top_toolbar={_layoutState.TopToolbarMode} " +
            $"queue={_layoutState.QueuePlacement}");
    }

    // ── GUI ────────────────────────────────────────────────────────────────

    public override void GUI_Inside()
    {
        _windowSpans = new TraceSpanFactory(_windowTrace, windowEditorTraceThresholds);
        CanvasChromeRouting routing = GetCanvasChromeRouting();
        using (WindowSpan(
                   "nodes.editor.window",
                   "nodes.editor",
                   ("palette_visible", _showPalette),
                   ("top_toolbar_mode", routing.TopToolbarMode),
                   ("queue_placement", routing.QueuePlacement)))
        {
            GuiSettingsButton();
            ImGui.SameLine();
            GuiCanvasTransformButton();
            if (routing.TopToolbarMode == TopToolbarMode.Inline)
            {
                using (WindowSpan("nodes.editor.toolbar", "nodes.editor.toolbar"))
                {
                    GuiTopToolbar();
                }
            }

            NodeEditorWidget? widget = EnsureActiveWidget("render");
            if (widget is not null)
            {
                using (WindowSpan("nodes.editor.prefs", "nodes.editor.prefs"))
                {
                    // EditorPrefs/OmfiThemePrefs live in the prefs lane; this
                    // named span keeps the trace vocabulary aligned with Python
                    // while the preference projection remains owned elsewhere.
                }
            }
            if (_showPalette && widget is not null)
            {
                Vector2 avail        = ImGui.GetContentRegionAvail();
                float     paletteWidth = MathF.Min(PALETTE_WIDTH, avail.X * 0.4f);
                using (WindowSpan("nodes.editor.palette", "nodes.editor.palette", ("width", paletteWidth)))
                {
                    ImGui.BeginChild("palette", new Vec2(paletteWidth, avail.Y), ImGuiChildFlags.Borders);
                    GuiPalette();
                    ImGui.EndChild();
                }

                ImGui.SameLine();
                using (WindowSpan("nodes.editor.canvas", "nodes.editor.canvas"))
                {
                    GuiEditorCanvas(widget, "editor");
                }
            }
            else
            {
                using (WindowSpan("nodes.editor.canvas", "nodes.editor.canvas"))
                {
                    GuiEditorCanvas(widget, "editor_full");
                }
            }
        }
    }

    private TraceSpan WindowSpan(string evt, string category, params (string Key, object? Value)[] fields) => _windowSpans?.Open(evt, category, fields) ?? TraceSpan.Null;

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
        CategoryNode root = new();
        foreach (NodeTypeDef tdef in model.GetAllTypes())
        {
            CategoryNode node = root;
            if (!string.IsNullOrEmpty(tdef.Category))
            {
                string[] parts = tdef.Category.Split('/');
                foreach (string rawPart in parts)
                {
                    if (string.IsNullOrEmpty(rawPart)) continue;
                    if (!node.Children.TryGetValue(rawPart, out CategoryNode? child))
                    {
                        child                  = new CategoryNode();
                        node.Children[rawPart] = child;
                    }
                    node = child;
                }
            }
            node.Types.Add(tdef);
        }
        return root;
    }

    private NodeEditorWidget? EnsureActiveWidget(string reason)
    {
        if (_widget is not null) return _widget;
        string? workflowId = App.Workspace.ActiveId;
        if (workflowId is null) return null;
        _trace.TraceEvent("workflow.window.rebind", $"reason={reason} workflow_id={workflowId}");
        App.Workspace.Activate(workflowId);
        return _widget;
    }

    private void GuiTopToolbar()
    {
        NodeToolsGui.GuiTitle();
        ImGui.SameLine();
        NodeToolsGui.GuiPanel(_widget, _showPalette, SetPaletteVisible);
        ImGui.Separator();
    }

    private void GuiSettingsButton()
    {
        if (ImGui.SmallButton("Settings"))
            ImGui.OpenPopup("##nodes_window_settings");
        if (ImGui.BeginPopup("##nodes_window_settings"))
        {
            ImGui.TextDisabled("Top toolbar");
            CanvasChromeRouting routing = GetCanvasChromeRouting();
            if (ImGui.RadioButton("Inline in window", routing.TopToolbarMode == TopToolbarMode.Inline))
                UpdateCanvasChromeRouting(TopToolbarMode.Inline);
            if (ImGui.RadioButton("Floating over canvas", routing.TopToolbarMode == TopToolbarMode.Floating))
                UpdateCanvasChromeRouting(TopToolbarMode.Floating);
            if (ImGui.RadioButton("Hidden", routing.TopToolbarMode == TopToolbarMode.Off))
                UpdateCanvasChromeRouting(TopToolbarMode.Off);
            ImGui.Separator();
            ImGui.TextDisabled($"Queue placement: {routing.QueuePlacement}");
            ImGui.EndPopup();
        }
    }

    private void GuiCanvasTransformButton()
    {
        ImGui.BeginDisabled(_widget is null);
        if (ImGui.SmallButton("View"))
            _widget?.NavigateToContent(0.0f);
        ImGui.EndDisabled();
    }

    private void GuiEditorCanvas(NodeEditorWidget? widget, string childId)
    {
        ImGui.BeginChild(childId, new Vec2(0.0f, 0.0f));
        if (widget is not null)
        {
            widget.Gui();
            GuiGalleryDropTarget();
            _pendingGizmoCtx = GizmoContext.BuildWindowGizmoContext(widget.Canvas.View, ImGui.GetContentRegionAvail());
        }
        else
        {
            Vector2 avail = ImGui.GetContentRegionAvail();
            ImGui.Dummy(new Vec2(MathF.Max(1.0f, avail.X), MathF.Max(1.0f, avail.Y)));
            DrawEditorOverlay("No workflow loaded", "Connect to ComfyUI or open a workflow to start editing.");
            _pendingGizmoCtx = null;
        }
        ImGui.EndChild();
    }

    private void DrawEditorOverlay(string title, string detail)
    {
        ImDrawListPtr drawList   = ImGui.GetWindowDrawList();
        Vector2       windowPos  = ImGui.GetWindowPos();
        Vector2       windowSize = ImGui.GetWindowSize();
        if (windowSize.X <= 1.0f || windowSize.Y <= 1.0f) return;

        Vector2 titleSize  = ImGui.CalcTextSize(title);
        Vector2 detailSize = ImGui.CalcTextSize(detail);
        float     boxW       = MathF.Min(windowSize.X - 24.0f, MathF.Max(titleSize.X, detailSize.X) + 44.0f);
        float     boxH       = titleSize.Y + detailSize.Y + 30.0f;
        if (boxW <= 1.0f || boxH <= 1.0f) return;

        Vec2 boxMin = new(windowPos.X + (windowSize.X - boxW) * 0.5f, windowPos.Y + (windowSize.Y - boxH) * 0.5f);
        Vec2 boxMax = new(boxMin.X + boxW, boxMin.Y + boxH);
        drawList.AddRectFilled(boxMin, boxMax, ImGui.GetColorU32(new Vec4(0.08f, 0.06f, 0.07f, 0.84f)), 8.0f);
        drawList.AddRect(boxMin, boxMax, ImGui.GetColorU32(new Vec4(1.0f, 1.0f, 1.0f, 0.18f)), 8.0f);
        drawList.AddText(new Vec2(boxMin.X + (boxW - titleSize.X) * 0.5f, boxMin.Y + 8.0f),
            ImGui.GetColorU32(new Vec4(1.0f, 1.0f, 1.0f, 0.94f)), title);
        drawList.AddText(new Vec2(boxMin.X + (boxW - detailSize.X) * 0.5f, boxMin.Y + titleSize.Y + 14.0f),
            ImGui.GetColorU32(new Vec4(1.0f, 1.0f, 1.0f, 0.68f)), detail);
    }

    private void GuiGalleryDropTarget()
    {
        ImGui.SetCursorPos(new Vec2(0.0f, 0.0f));
        ImGui.SetNextItemAllowOverlap();
        ImGui.InvisibleButton("##gallery_drop", ImGui.GetWindowSize());
        if (!ImGui.BeginDragDropTarget()) return;
        try
        {
            int? dragId = AcceptIntPayload("GALLERY_PNG");
            if (dragId is not null) OnGalleryDrop?.Invoke(dragId.Value);
        }
        finally
        {
            ImGui.EndDragDropTarget();
        }
    }

    private static int? AcceptIntPayload(string type)
    {
        ImGuiPayloadPtr payload = ImGui.AcceptDragDropPayload(type, ImGuiDragDropFlags.None);
        if (payload.DataSize < sizeof(int) || payload.Data == IntPtr.Zero) return null;
        byte[] buffer = new byte[Math.Min(payload.DataSize, sizeof(int))];
        Marshal.Copy(payload.Data, buffer, 0, buffer.Length);
        return BitConverter.ToInt32(buffer, 0);
    }

    private void GuiPalette()
    {
        ImGui.SetNextItemWidth(-1.0f);
        ImGui.InputTextWithHint("##palette_search", "Search nodes...", ref _searchText, 256);
        ImGui.Separator();

        NodeEditorWidget? widget = _widget;
        if (widget is null || widget.Model is null)
        {
            ImGui.TextDisabled("No workflow loaded");
            return;
        }

        if (!string.IsNullOrEmpty(_searchText)) GuiPaletteSearch(widget.Model);
        else GuiPaletteTree();
    }

    private void GuiPaletteSearch(INodeGraph model)
    {
        string query = _searchText.ToLowerInvariant();
        int count = 0;
        foreach (NodeTypeDef tdef in model.GetAllTypes())
        {
            string label = string.IsNullOrEmpty(tdef.Label) ? tdef.TypeId : tdef.Label;
            if (!label.ToLowerInvariant().Contains(query) && !tdef.TypeId.ToLowerInvariant().Contains(query))
                continue;
            if (ImGui.Selectable($"{label}##search_{tdef.TypeId}", false))
                AddNode(tdef.TypeId);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{tdef.TypeId}\n{tdef.Category}");
            count++;
        }
        if (count == 0) ImGui.TextDisabled("No matching nodes");
    }

    private void GuiPaletteTree()
    {
        if (_catTree is null) return;
        GuiCatNode(_catTree);
    }

    private void GuiCatNode(CategoryNode node)
    {
        foreach ((string name, CategoryNode child) in node.Children)
        {
            if (ImGui.TreeNode(name))
            {
                GuiCatNode(child);
                ImGui.TreePop();
            }
        }
        foreach (NodeTypeDef tdef in node.Types)
        {
            string label = string.IsNullOrEmpty(tdef.Label) ? tdef.TypeId : tdef.Label;
            if (ImGui.Selectable($"{label}##cat_{tdef.TypeId}", false))
                AddNode(tdef.TypeId);
            if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(tdef.Description))
                ImGui.SetTooltip(tdef.Description);
        }
    }

    private void AddNode(string typeId)
    {
        INodeGraph? model = _widget?.Model;
        model?.AddNode(typeId, new Vec2(400.0f, 300.0f));
    }

    private void OnNodeRename(string nodeId, string currentTitle)
    {
        NodeEditorWidget? widget = _widget;
        if (widget is null) return;
        _pendingNodeRename = (widget.Model, nodeId, currentTitle);
        _trace.TraceEvent("nodes.rename.request", $"node_id={nodeId} current_title={currentTitle}");
        DialogWindow wnd = new(App);
        wnd.Setup(
            "Rename Node",
            "Type a new title for this node.",
            DialogType.Input,
            ConfirmNodeRename,
            CancelNodeRename,
            currentTitle,
            "node title");
        App.OpenWindow(wnd);
    }

    private void OnNodeInfo(string nodeId)
    {
        _trace.TraceEvent("nodes.info.open", $"node_id={nodeId}");
        if (App.WindowSet.properties is not null)
            App.OpenWindow(App.WindowSet.properties);
    }

    private void CancelNodeRename(BaseWindow _)
    {
        if (_pendingNodeRename is not null)
            _trace.TraceEvent("nodes.rename.cancel", $"active_tab={_activeTabId}");
        _pendingNodeRename = null;
    }

    private void ConfirmNodeRename(BaseWindow _, string? value)
    {
        (INodeGraph Model, string NodeId, string CurrentTitle)? pending = _pendingNodeRename;
        _pendingNodeRename = null;
        if (pending is null) return;
        string newTitle = (value as string ?? "").Trim();
        if (newTitle == (pending.Value.CurrentTitle ?? "").Trim()) return;
        pending.Value.Model.SetNodeTitle(pending.Value.NodeId, newTitle);
        string resolvedTitle = string.IsNullOrEmpty(newTitle) ? "default title" : newTitle;
        _trace.TraceTransition(
            "nodes.rename",
            string.IsNullOrEmpty(pending.Value.CurrentTitle) ? "none" : pending.Value.CurrentTitle,
            resolvedTitle);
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
        public List<NodeTypeDef>                Types    { get; } = new();
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────

    /// <summary>Layout-close is not teardown; widget survives workspace hops.</summary>
    public override void GUI_Closed()
    {
        _trace.TraceEvent(
            "nodes.window.closed",
            $"active_tab={_activeTabId} has_widget={_widget is not null} palette={_showPalette}");
    }

    /// <summary>Rebind the app's active workflow when the window comes back.</summary>
    public override void GUI_Opened()
    {
        _trace.TraceEvent(
            "nodes.window.opened",
            $"active_tab={_activeTabId} has_widget={_widget is not null} palette={_showPalette}");
        EnsureActiveWidget("window_open");
    }

    public override void GUI_AfterWindows()
    {
        GizmoContext? ctx = _pendingGizmoCtx;
        _pendingGizmoCtx = null;
        if (ctx is null) return;

        CanvasChromeRouting routing = GetCanvasChromeRouting();
        if (routing.TopToolbarMode == TopToolbarMode.Floating &&
            _canvasGizmos.TryGetValue(RunnerGizmo.ID, out ICanvasGizmoActor? runnerObj) &&
            runnerObj is RunnerGizmo runner)
        {
            GizmoSize? size = runner.Measure(ctx);
            if (size is not null)
                runner.Draw(ctx.WithBounds(
                    ctx.Left,
                    ctx.Right,
                    ctx.Top,
                    ctx.Top + MathF.Max(1.0f, size.Height)));
        }

        if (routing.QueuePlacement == QueuePlacement.Card &&
            _canvasGizmos.TryGetValue("queue", out ICanvasGizmoActor? queueObj) &&
            queueObj is QueueGizmo queue)
        {
            GizmoSize? size = queue.Measure(ctx);
            if (size is not null)
                queue.Draw(ctx.WithBounds(
                    ctx.Right - MathF.Max(1.0f, size.Width),
                    ctx.Right,
                    ctx.Bottom - MathF.Max(1.0f, size.Height),
                    ctx.Bottom));
        }
    }

    /// <summary>Explicit teardown -- call on app exit.</summary>
    public void Destroy()
    {
        _widget?.Destroy();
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
    IReadOnlyDictionary<string, EditorSessionState>? EditorSessions = null,
    TopToolbarMode TopToolbarMode = TopToolbarMode.Floating,
    QueuePlacement QueuePlacement = QueuePlacement.Card) : ILayoutState
{
    public JsonObject ToJsonObject()
    {
        JsonObject editorSessions = new();
        if (EditorSessions is not null)
        {
            foreach ((string tabId, EditorSessionState state) in EditorSessions)
                editorSessions[tabId] = JsonSerializer.SerializeToNode(state.ToDict());
        }

        return new JsonObject
        {
            ["show_palette"] = ShowPalette,
            ["top_toolbar_mode"] = CanvasChromeRouting.LegacyToolsLayout(TopToolbarMode) == "above"
                ? "inline"
                : CanvasChromeRouting.LegacyToolsLayout(TopToolbarMode),
            ["queue_placement"] = QueuePlacement switch
            {
                QueuePlacement.Toolbar => "toolbar",
                QueuePlacement.Card    => "card",
                QueuePlacement.Off     => "off",
                var _                  => "card"
            },
            ["tools_layout"]    = CanvasChromeRouting.LegacyToolsLayout(TopToolbarMode),
            ["editor_sessions"] = editorSessions
        };
    }

    public static NodesWindowLayoutState FromConfig(JsonObject raw)
    {
        bool                                    showPalette = ReadBool(raw, "show_palette", true);
        CanvasChromeRouting                    routing     = CanvasChromeRouting.FromLayoutConfig(raw);
        Dictionary<string, EditorSessionState> sessions    = new();
        JsonNode?                              rawSessions = raw.TryGetPropertyValue("editor_sessions", out JsonNode? value) ? value : null;
        foreach ((string tabId, JsonNode? payload) in ReadSessionPayloads(rawSessions))
            sessions[tabId] = EditorSessionFromPayload(payload);
        return new NodesWindowLayoutState(
            showPalette,
            sessions,
            routing.TopToolbarMode,
            routing.QueuePlacement);
    }

    private static bool ReadBool(JsonObject raw, string key, bool fallback)
    {
        if (!raw.TryGetPropertyValue(key, out JsonNode? value) || value is null) return fallback;
        if (value is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<bool>(out bool parsedBool)) return parsedBool;
            if (jsonValue.TryGetValue<string>(out string? parsedString)
                && bool.TryParse(parsedString, out bool parsed))
                return parsed;
        }
        return fallback;
    }

    private static IEnumerable<(string TabId, JsonNode? Payload)> ReadSessionPayloads(JsonNode? raw)
    {
        if (raw is not JsonObject jsonObject) yield break;
        foreach ((string key, JsonNode? value) in jsonObject)
            yield return (key, value);
    }

    private static EditorSessionState EditorSessionFromPayload(JsonNode? payload)
    {
        if (payload is not JsonObject raw) return new EditorSessionState();

        Dictionary<string, object> dict = new();
        if (raw.TryGetPropertyValue("pan", out JsonNode? pan))
            dict["pan"] = ReadFloatList(pan);
        if (raw.TryGetPropertyValue("zoom", out JsonNode? zoom))
            dict["zoom"] = ReadFloat(zoom, 1.0f);
        if (raw.TryGetPropertyValue("selected_nodes", out JsonNode? selectedNodes))
            dict["selected_nodes"] = ReadStringList(selectedNodes);
        if (raw.TryGetPropertyValue("selected_edges", out JsonNode? selectedEdges))
            dict["selected_edges"] = ReadStringList(selectedEdges);

        return EditorSessionState.FromDict(dict);
    }

    private static IReadOnlyList<float> ReadFloatList(JsonNode? value)
    {
        List<float> result = new();
        if (value is not JsonArray array) return result;
        foreach (JsonNode? item in array)
            result.Add(ReadFloat(item, 0.0f));
        return result;
    }

    private static float ReadFloat(JsonNode? value, float fallback)
    {
        if (value is not JsonValue jsonValue) return fallback;
        if (jsonValue.TryGetValue<float>(out float f)) return f;
        if (jsonValue.TryGetValue<double>(out double d)) return (float)d;
        if (jsonValue.TryGetValue<int>(out int i)) return i;
        if (jsonValue.TryGetValue<long>(out long l)) return l;
        if (jsonValue.TryGetValue<string>(out string? s)
            && float.TryParse(
                s,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out float parsed))
            return parsed;
        return fallback;
    }

    private static IReadOnlyList<string> ReadStringList(JsonNode? value)
    {
        List<string> result = new();
        if (value is not JsonArray array) return result;
        foreach (JsonNode? item in array)
        {
            string? text = ReadString(item);
            if (!string.IsNullOrEmpty(text)) result.Add(text);
        }
        return result;
    }

    private static string? ReadString(JsonNode? value)
    {
        if (value is null) return null;
        if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out string? s)) return s;
        return value.ToString();
    }
}
