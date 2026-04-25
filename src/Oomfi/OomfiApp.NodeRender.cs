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

public partial class OomfiApp
{
    // private ComfyNodeRenderer _nodeRenderer = new();


    /// <summary>
    /// Swap in a fresh node-render delegate and rewire live editor surfaces.
    /// Port of Python ``_rebind_node_render_delegate``.
    /// </summary>
    private void RebindNodeRenderDelegate(string reason, string? modulePath = null)
    {
        // TODO this is sus, shouldn't be needed
        ComfyNodeRenderer? old = _nodeRenderer;
        // Python: `release_prompt_shortcut_capture` opportunistically called.
        old.ReleasePromptShortcutCapture();
        ComfyNodeRenderer d = BuildNodeRenderDelegate();
        _nodeRenderer = d;

        // Devtools register — skipped in C# port until a DevBridge lands.
        int tabs = windowset?.editor is { } ed && ed.Widgets is { } w ? w.Count : 0;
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
    private NodesWindow? LiveEditorWindow()
    {
        NodesWindow? editor = windowset?.editor;
        if (editor is not null && window.Contains(editor)) return editor;
        foreach (BaseWindow wnd in window)
        {
            if (wnd is NodesWindow nw && nw.ImId == "Nodes")
            {
                if (windowset is not null) windowset.editor = nw;
                return nw;
            }
        }
        return null;
    }

    private Dictionary<string, bool> BindEditorGizmos(NodesWindow editor)
    {
        if (net is null || nodeOutputs is null || workspace is null)
            return new Dictionary<string, bool>();
        return new Dictionary<string, bool>
        {
            ["runner"] = editor.BindCanvasGizmo("runner", new GizmoBindArgs(net, editor)),
            ["queue"] = editor.BindCanvasGizmo(
                "queue", new GizmoBindArgs(net, nodeOutputs, (Func<string?, string>)workspace.GetLabel)),
            ["node_tools"] = editor.BindCanvasGizmo("node_tools", editor)
        };
    }

    /// <summary>
    /// Repair live editor wiring after construction or hot reload. One
    /// operator owns the editor-side collaborator graph: delegate,
    /// gallery-drop callback, shared font source, and the floating gizmos.
    /// Port of Python ``_rewire_editor_window``.
    /// </summary>
    private void RewireEditorWindow(string reason, string? modulePath = null)
    {
        NodesWindow? prior  = new AppWindowSet(w => OpenWindow(w))?.editor;
        NodesWindow? editor = LiveEditorWindow();
        if (editor is null)
        {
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
