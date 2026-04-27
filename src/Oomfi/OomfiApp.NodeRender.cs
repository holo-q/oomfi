using Vibekit.Canvas;

// Node renderer + the editor rewiring it drives.
//
// ComfyNodeRenderer is the ComfyUI-specific node render surface (missing-node
// telegraphy, input widgets, gallery-drop pins, screen-space balloons). It
// lives under Oomfi.Platform but the live instance is owned by the app shell
// so hot-reload can swap the implementing type without tearing down the
// editor. This partial keeps:
//
//   - the renderer field
//   - the editor-facing read surface (ActiveEditorWidget, zoom, shortcut
//     capture) that the renderer reaches for via IComfyRenderHost
//   - the renderer refresh / editor rewire operators that run on app start
//     and on hot reload
namespace Oomfi;

public partial class OomfiApp
{
    // ComfyNodeRenderer needs (NodeEditorWidget, ComfyNet) — instantiation
    // is therefore deferred until the editor is alive. We build it inside
    // RewireEditorWindow once a NodesWindow appears.
    private ComfyNodeRenderer? _nodeRenderer;

    /// <summary>
    /// Build a fresh ComfyNodeRenderer wired to the live editor + server.
    ///
    /// The renderer owns NodeImageStore now (see Render/ComfyNodeRenderer.cs).
    /// The store has two app-scoped knobs that don't belong in its
    /// (ComfyNet, NodeEditorWidget) constructor pair: a notifier surface
    /// for toasts, and a gallery drag-id → path resolver. Both are wired
    /// here so the renderer's image surface is fully live before the
    /// editor sees it.
    /// </summary>
    private ComfyNodeRenderer? BuildNodeRenderer()
    {
        NodesWindow? ed = LiveEditorWindow();
        NodeEditorWidget? widget = ed?.ActiveWidget;
        if (widget is null) return null;
        ComfyNodeRenderer renderer = new(widget, net, Textures, GetArtifactTexture);
        renderer.Images.notifier            = notifier;
        renderer.Images.galleryDragResolver = ResolveGalleryDragPath;
        return renderer;
    }

    /// <summary>
    /// Swap in a fresh node renderer and rewire live editor surfaces.
    /// Ported from Python's node-render-delegate refresh path.
    /// </summary>
    private void RefreshNodeRenderer(string reason, string? modulePath = null)
    {
        ComfyNodeRenderer? oldRenderer = _nodeRenderer;

        // Release any prior shortcut capture; the renderer is the only
        // collaborator that can hold an editor-overlay shortcut handle.
        oldRenderer?.ReleasePromptShortcutCapture();
        // Hot reload abandons the old renderer, so terminate its image store:
        // this releases TextureRefs and rejects late async preview/upload completions.
        oldRenderer?.Images.Dispose();
        _nodeRenderer = BuildNodeRenderer();

        // Devtools register — skipped in C# port until a DevBridge lands.
        int tabs = editor is { Widgets: { } w } ed ? w.Count : 0;
        _log.TraceEvent(
            "workflow.renderer.refreshed",
            $"reason={reason} module={modulePath ?? ""} editor_tabs={tabs}");
    }

    private void OnNodeRenderReload(ReloadResult result) =>
        RefreshNodeRenderer("hot_reload", result.ModulePath);

    /// <summary>
    /// Return the live Nodes window, repairing stale windowset handles.
    /// Port of Python ``_live_editor_window``.
    /// </summary>
    private NodesWindow? LiveEditorWindow()
    {
        // Window slots live directly on OomfiApp (no AppWindowSet wrapper).
        if (editor is not null && window.Contains(editor)) return editor;
        foreach (BaseWindow wnd in window)
        {
            if (wnd is NodesWindow nw && nw.ImId == "Nodes")
            {
                editor = nw;
                return nw;
            }
        }
        return null;
    }

    private Dictionary<string, bool> AttachEditorGizmos(NodesWindow editorWnd)
    {
        if (net is null || workspace is null)
            return new Dictionary<string, bool>();
        return new Dictionary<string, bool>
        {
            ["runner"]     = editorWnd.AttachCanvasGizmo("runner", new GizmoAttachArgs(net, editorWnd)),
            ["queue"]      = editorWnd.AttachCanvasGizmo("queue",  new GizmoAttachArgs(net, workspace)),
            ["node_tools"] = editorWnd.AttachCanvasGizmo("node_tools", editorWnd)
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
        NodesWindow? prior   = editor;
        NodesWindow? current = LiveEditorWindow();
        if (current is null)
        {
            _log.TraceEvent("editor.window.rewire",
                $"reason={reason} status=missing_editor");
            return;
        }
        bool replacedHandle = !ReferenceEquals(prior, current);
        current.OnGalleryDrop = OnGalleryDrop;
        if (_nodeRenderer is not null) current.SetRenderer(_nodeRenderer);
        Dictionary<string, bool> attached = AttachEditorGizmos(current);
        CanvasChromeRouting      routing = current.GetCanvasChromeRouting();
        _log.TraceEvent(
            "editor.window.rewire",
            $"reason={reason} module={modulePath ?? ""} replaced={replacedHandle} " +
            $"top_toolbar={routing.TopToolbarMode} queue_placement={routing.QueuePlacement} " +
            $"runner_attached={attached.GetValueOrDefault("runner")} " +
            $"queue_attached={attached.GetValueOrDefault("queue")} " +
            $"node_tools_attached={attached.GetValueOrDefault("node_tools")}");
    }

    private void OnEditorGizmoReload(ReloadResult result) =>
        RewireEditorWindow("hot_reload", result.ModulePath);
}
