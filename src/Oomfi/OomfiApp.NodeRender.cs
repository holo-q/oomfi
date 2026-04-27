using Oomfi.Chrome;
using Oomfi.Platform.Render;
using Oomfi.Windows;

using Vibekit.Canvas;
using Vibekit.Canvas.Gizmos;
using Vibekit.Nodes.Editor;

// Node renderer + editor lifecycle wiring.
//
// ComfyNodeRenderer is the ComfyUI-specific node render surface (missing-node
// telegraphy, input widgets, gallery-drop pins, screen-space balloons). It
// lives under Oomfi.Platform but the live instance is owned by the app shell.
// The node editor itself is stable: .NET hot reload patches method bodies in
// place, and rude edits restart the app. This partial keeps:
//
//   - the renderer field
//   - the editor-facing read surface (ActiveEditorWidget, zoom, shortcut
//     capture) that the renderer reaches for via IComfyRenderHost
//   - the one-time editor window connection and workflow activation operators
namespace Oomfi;

public partial class OomfiApp
{
    // ComfyNodeRenderer needs the real NodeEditorWidget + ComfyNet pair.
    // The widget is born at the workflow-tab activation boundary because
    // its constructor needs the tab graph/undo state, not a placeholder.
    private ComfyNodeRenderer? _nodeRenderer;
    private NodesWindow?       _connectedEditorWindow;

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
        ComfyNodeRenderer renderer = new(widget, net, Textures, GetArtifactTexture, RevealArtifactEntry);
        renderer.Images.notifier            = notifier;
        renderer.Images.galleryDragResolver = ResolveGalleryDragPath;
        return renderer;
    }

    /// <summary>
    /// Swap in a fresh node renderer and push it to the live editor.
    /// </summary>
    private void RefreshNodeRenderer(string reason, string? modulePath = null)
    {
        NodesWindow?        current     = LiveEditorWindow();
        ComfyNodeRenderer? oldRenderer = _nodeRenderer;

        // Release any prior shortcut capture; the renderer is the only
        // collaborator that can hold an editor-overlay shortcut handle.
        oldRenderer?.ReleasePromptShortcutCapture();
        // Refresh abandons the old renderer, so terminate its image store:
        // this releases TextureRefs and rejects late async preview/upload completions.
        oldRenderer?.Images.Dispose();
        _nodeRenderer = BuildNodeRenderer();
        current?.SetRenderer(_nodeRenderer);

        // Devtools register — skipped in C# port until a DevBridge lands.
        int tabs = editor is { Widgets: { } w } ed ? w.Count : 0;
        _log.TraceEvent(
            "workflow.renderer.refreshed",
            $"reason={reason} module={modulePath ?? ""} editor_tabs={tabs}");
    }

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
            ["runner"] = editorWnd.AttachCanvasGizmo("runner", new GizmoAttachArgs(net, editorWnd)),
            ["queue"]  = editorWnd.AttachCanvasGizmo("queue",  new GizmoAttachArgs(net, workspace))
        };
    }

    /// <summary>
    /// Connect the long-lived NodesWindow to app-owned services. This runs at
    /// window construction or when LiveEditorWindow discovers a replacement
    /// handle; workflow activation and .NET hot reload do not recreate the
    /// editor widget.
    /// </summary>
    private void EnsureEditorWindowConnected(NodesWindow current, string reason)
    {
        if (ReferenceEquals(_connectedEditorWindow, current)) return;

        bool replacedHandle = _connectedEditorWindow is not null;
        current.OnGalleryDrop = OnGalleryDrop;
        Dictionary<string, bool> attached = AttachEditorGizmos(current);
        CanvasChromeRouting      routing = current.GetCanvasChromeRouting();
        _log.TraceEvent(
            "editor.window.connected",
            $"reason={reason} replaced={replacedHandle} " +
            $"top_toolbar={routing.TopToolbarMode} queue_placement={routing.QueuePlacement} " +
            $"runner_attached={attached.GetValueOrDefault("runner")} " +
            $"queue_attached={attached.GetValueOrDefault("queue")}");
        _connectedEditorWindow = current;
    }

    private void OnWorkspaceTabActivated(WorkflowTab tab) =>
        ActivateEditorWorkflow(tab, "workspace.tab_activated");

    /// <summary>
    /// Workspace activation is the single editor lifecycle driver: activate
    /// the tab's graph/undo in NodesWindow first, then create or push the
    /// renderer now that a live NodeEditorWidget exists.
    /// </summary>
    private void ActivateEditorWorkflow(WorkflowTab tab, string reason)
    {
        NodesWindow? current = LiveEditorWindow();
        if (current is null)
        {
            _log.TraceEvent(
                "editor.workflow.activate",
                $"reason={reason} tab={tab.ID} status=missing_editor");
            return;
        }

        EnsureEditorWindowConnected(current, reason);

        NodeEditorWidget? before = current.ActiveWidget;
        current.ActivateTab(
            tab.ID,
            tab.graph,
            before is null ? null : _nodeRenderer,
            tab.Undo);

        NodeEditorWidget? after = current.ActiveWidget;
        if (after is null)
        {
            _log.TraceEvent(
                "editor.workflow.activate",
                $"reason={reason} tab={tab.ID} status=missing_widget");
            return;
        }

        if (_nodeRenderer is null || !ReferenceEquals(before, after))
            RefreshNodeRenderer(reason);

        _log.TraceEvent(
            "editor.workflow.activate",
            $"reason={reason} tab={tab.ID} widget_created={!ReferenceEquals(before, after)} " +
            $"renderer={_nodeRenderer?.GetType().Name ?? "null"}");
    }
}
