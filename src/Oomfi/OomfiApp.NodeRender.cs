using Vibekit.Canvas;

// Node-render delegate + the editor rewiring it drives.
//
// ComfyNodeRenderer is the ComfyUI-specific node render surface (missing-node
// telegraphy, input widgets, gallery-drop pins, screen-space balloons). It
// lives under Oomfi.Platform but the live instance is owned by the app shell
// so hot-reload can swap the implementing type without tearing down the
// editor. This partial keeps:
//
//   - the registry + delegate fields
//   - the editor-facing read surface (ActiveEditorWidget, zoom, shortcut
//     capture) that the renderer reaches for via IComfyRenderHost
//   - the rebind/rewire operators that run on app start and on hot reload
namespace Oomfi;

public partial class OomfiApp {
    private NodeRegistry      _nodeRegistry;
    private ComfyNodeRenderer _nodeRenderer;

    public NodeRegistry Registry =>
        _nodeRegistry ?? throw new InvalidOperationException("OomfiApp.Registry accessed before OnSetup.");

    public NodeEditorWidget? ActiveEditorWidget => _windowset?.editor?.ActiveWidget;
    public float             ActiveCanvasZoom   => ActiveEditorWidget?.Canvas.zoom ?? 1.0f;

    public void SyncPromptShortcutCapture() => ActiveEditorWidget?.Overlays._sync_shortcut_capture();
    public void ReleasePromptShortcutCapture() => ActiveEditorWidget?.Overlays.ReleaseShortcutCapture();

    /// <summary>
    /// Port of Python ``_build_node_render_delegate``. Python pulls the class
    /// from ``import_module('oomfi.widgets.nodes.comfy_node_render_delegate')``
    /// each call so hot reload can swap the class without reloading oomfi.app.
    /// In C# without live module reload we construct the concrete type
    /// directly; the "live class pointer" seam is not expressible the same way.
    /// </summary>
    private ComfyNodeRenderer BuildNodeRenderDelegate() {
        ComfyNodeRenderer d = new();
        d.BindApp(this);
        return d;
    }

    /// <summary>
    /// Swap in a fresh node-render delegate and rewire live editor surfaces.
    /// Port of Python ``_rebind_node_render_delegate``.
    /// </summary>
    private void RebindNodeRenderDelegate(string reason, string? modulePath = null) {
        ComfyNodeRenderer? old = _nodeRenderer;
        // Python: `release_prompt_shortcut_capture` opportunistically called.
        old.ReleasePromptShortcutCapture();
        ComfyNodeRenderer d = BuildNodeRenderDelegate();
        _nodeRenderer = d;
        _workspace.BindDelegate(d);
        if (_windowset.editor is { } editor)
            editor.RebindDelegate(d);
        // Devtools register — skipped in C# port until a DevBridge lands.
        int tabs = _windowset?.editor is { } ed && ed.Widgets is { } w ? w.Count : 0;
        _log.TraceEvent(
            "workflow.delegate.rebound",
            $"reason={reason} module={modulePath ?? ""} editor_tabs={tabs}");
    }

    private void OnNodeRenderReload(ReloadResult result) =>
        RebindNodeRenderDelegate("hot_reload", result.ModulePath);

    /// <summary>
    /// Return the live Nodes window, repairing stale windowset handles.
    /// Port of Python ``_live_editor_window``.
    /// </summary>
    private NodesWindow? LiveEditorWindow() {
        NodesWindow? editor = _windowset?.editor;
        if (editor is not null && window.Contains(editor)) return editor;
        foreach (BaseWindow wnd in window) {
            if (wnd is NodesWindow nw && nw.ImId == "Nodes") {
                if (_windowset is not null) _windowset.editor = nw;
                return nw;
            }
        }
        return null;
    }

    private Dictionary<string, bool> BindEditorGizmos(NodesWindow editor) {
        if (_net is null || _outputHistory is null || _workspace is null)
            return new Dictionary<string, bool>();
        return new Dictionary<string, bool> {
            ["runner"] = editor.BindCanvasGizmo("runner", new GizmoBindArgs(_net, editor)),
            ["queue"] = editor.BindCanvasGizmo(
                "queue", new GizmoBindArgs(_net, _outputHistory, (Func<string?, string>)_workspace.GetLabel)),
            ["node_tools"] = editor.BindCanvasGizmo("node_tools", editor)
        };
    }

    /// <summary>
    /// Repair live editor wiring after construction or hot reload. One
    /// operator owns the editor-side collaborator graph: delegate,
    /// gallery-drop callback, shared font source, and the floating gizmos.
    /// Port of Python ``_rewire_editor_window``.
    /// </summary>
    private void RewireEditorWindow(string reason, string? modulePath = null) {
        NodesWindow? prior  = _windowset?.editor;
        NodesWindow? editor = LiveEditorWindow();
        if (editor is null) {
            _log.TraceEvent("editor.window.rewire",
                $"reason={reason} status=missing_editor");
            return;
        }
        bool replacedHandle = !ReferenceEquals(prior, editor);
        editor.OnGalleryDrop = OnGalleryDrop;
        if (_nodeRenderer is not null) editor.RebindDelegate(_nodeRenderer);
        Dictionary<string, bool> bound   = BindEditorGizmos(editor);
        CanvasChromeRouting      routing = editor.GetCanvasChromeRouting();
        _log.TraceEvent(
            "editor.window.rewire",
            $"reason={reason} module={modulePath ?? ""} replaced={replacedHandle} " +
            $"top_toolbar={routing.TopToolbarMode} queue_placement={routing.QueuePlacement} " +
            $"runner_bound={bound.GetValueOrDefault("runner")} " +
            $"queue_bound={bound.GetValueOrDefault("queue")} " +
            $"node_tools_bound={bound.GetValueOrDefault("node_tools")}");
    }

    private void OnEditorGizmoReload(ReloadResult result) =>
        RewireEditorWindow("hot_reload", result.ModulePath);
}
