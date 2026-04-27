using Oomfi.Platform.Graph;
using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Render;

using Vibekit.Core.Render;
using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Net.Media;

/// <summary>
/// LoadImage / SaveImage chrome state — preview textures, upload picker
/// scratch, gallery-drop routing, and async assignment plumbing for the
/// ComfyUI node renderer.
///
/// Owned by <see cref="ComfyNodeRenderer"/>: every dependency reachable from
/// the renderer is plumbed through the typed <c>(ComfyNet, NodeEditorWidget)</c>
/// pair. The previous shape took four <c>Func&lt;...&gt;</c> resolvers from the
/// app shell — those have been collapsed into typed property accessors. The
/// only remaining app-side knobs are <see cref="notifier"/> (toast surface) and
/// <see cref="galleryDragResolver"/> (gallery drag-id → path lookup; null means
/// gallery drops are silently ignored, which is fine until a gallery surface
/// exists to wire it).
/// </summary>
public sealed class NodeImageStore : IDisposable
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.node_image_store");

    public static readonly IReadOnlyList<(string label, string pattern)> ImageUploadFilters =
    [
        ("Image files", "*.png *.jpg *.jpeg *.webp *.bmp"),
        ("All files", "*")
    ];

    /// <summary>Toast surface for assignment + dialog feedback. Wired by the app shell.</summary>
    public INotifier? notifier;

    /// <summary>
    /// Resolve a gallery drag-id → source image path. App-wired; null when
    /// no gallery is active so <see cref="AssignGalleryEntry"/> graceful-falls
    /// instead of throwing.
    /// </summary>
    public Func<int, string?>? galleryDragResolver;

    private readonly ComfyNet         _net;
    private readonly NodeEditorWidget _editor;
    private readonly TextureManager   _textures;
    private readonly object           _pendingLock = new();

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> _previews           = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewFetches     = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewMisses      = new();
    private readonly List<PendingNodeImagePreview>                                  _pendingPreviews    = new();
    private readonly List<PendingNodeImageAssignment>                               _pendingAssignments = new();

    private PendingNodeImagePicker? _pendingPicker;
    private string?                 _pendingPickerPath;
    private bool                    _disposed;

    public NodeImageStore(ComfyNet net, NodeEditorWidget editor, TextureManager textures)
    {
        _net      = net;
        _editor   = editor;
        _textures = textures;
    }

    // Typed accessors — replace the four Func<> closures the python port
    // carried over. All resolution flows through the renderer's owned
    // (ComfyNet, NodeEditorWidget) pair so callers can never see a stale
    // workspace handle.
    private OomfiWorkspace workspace        => _net.workspace;
    private WorkflowTab?   activeTab        => _net.workspace.Active;
    private WorkflowId?    activeWorkflowId => WorkflowId.FromNullable(_net.workspace.ActiveID);
    private NodeKey?       selectedNode     => _editor.SelectedNode;
    private NodeCatalog    schemas          => _net.nodeCatalog;

    public void Reset()
    {
        lock (_pendingLock)
        {
            _pendingPreviews.Clear();
            _pendingAssignments.Clear();
            _previewFetches.Clear();
            _previewMisses.Clear();
        }
        _pendingPicker     = null;
        _pendingPickerPath = null;
        foreach (NodeImagePreview preview in _previews.Values)
            preview.Dispose();
        _previews.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Reset();
        notifier            = null;
        galleryDragResolver = null;
    }

    public NodeImagePreview? Preview(string imagePath, string folderType = "input") =>
        !_disposed && _previews.TryGetValue((folderType, imagePath), out NodeImagePreview? p) ? p : null;

    public void RequestPreview(string imagePath, string folderType = "input")
    {
        if (_disposed) return;
        imagePath = (imagePath ?? string.Empty).Trim();
        if (imagePath.Length == 0) return;
        (string folderType, string imagePath) key = (folderType, imagePath);
        lock (_pendingLock)
        {
            if (_disposed) return;
            if (_previews.ContainsKey(key) || _previewFetches.Contains(key) || _previewMisses.Contains(key))
                return;
            _previewFetches.Add(key);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                byte[]? data = await _net.FetchNodeImagePreview(imagePath, folderType);
                if (data is { Length: > 0 })
                    StagePreview(imagePath, folderType, data);
                else
                    NotePreviewMissing(imagePath, folderType);
            } catch (Exception e)
            {
                log.TraceEvent("workflow.media.preview.failed",
                    $"path={imagePath} folder={folderType} error={e.GetType().Name}");
                NotePreviewMissing(imagePath, folderType);
            }
        });
    }

    public void NotePreviewMissing(string imagePath, string folderType)
    {
        (string folderType, string imagePath) key = (folderType, imagePath);
        lock (_pendingLock)
        {
            if (_disposed) return;
            _previewMisses.Add(key);
            _previewFetches.Remove(key);
        }
    }

    public void StagePreview(string imagePath, string folderType, byte[] imageBytes)
    {
        (string folderType, string imagePath) key = (folderType, imagePath);
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingPreviews.Add(new PendingNodeImagePreview(imagePath, folderType, imageBytes));
            _previewMisses.Remove(key);
            _previewFetches.Remove(key);
        }
    }

    public void StageAssignment(
        string workflow,
        string nodeId,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input") =>
        StageAssignment(WorkflowId.From(workflow), NodeKey.New(nodeId), pinName, imagePath, imageBytes, folderType);

    public void StageAssignment(
        WorkflowId workflow,
        NodeKey node,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input")
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingAssignments.Add(new PendingNodeImageAssignment(
                workflow, node, pinName, imagePath, imageBytes, folderType));
        }
    }

    public void OpenPicker(NodeKey node, string pinName)
    {
        if (_disposed) return;
        if (activeWorkflowId is not { } workflow) return;
        _pendingPicker     = new PendingNodeImagePicker(workflow, node, pinName);
        _pendingPickerPath = null;
        log.TraceEvent("node_images.picker.open", $"workflow={workflow} node={node} pin={pinName}");
    }

    public void AssignGalleryEntry(NodeKey node, string pinName, int dragId)
    {
        if (_disposed) return;
        // galleryDragResolver is wired by whoever owns gallery drag state.
        // Null = no gallery active; drop is silently ignored (graceful).
        string? path = galleryDragResolver?.Invoke(dragId);
        if (path is null) return;
        if (activeWorkflowId is not { } workflow) return;
        RouteImagePath(path, workflow, node, pinName);
    }

    public void Drain()
    {
        if (_disposed) return;
        while (TakeAssignment() is { } assignment)
        {
            ApplyAssignment(assignment);
        }

        while (TakePreview() is { } pending)
        {
            TextureRef texture = _textures.CreateImage(pending.ImageBytes, pending.ImagePath);
            (string FolderType, string ImagePath) key = (pending.FolderType, pending.ImagePath);
            if (_previews.TryGetValue(key, out NodeImagePreview? existing))
                existing.Dispose();
            _previews[key] = new NodeImagePreview
            {
                Texture    = texture,
                Width      = texture.Width,
                Height     = texture.Height,
                ImagePath  = pending.ImagePath,
                FolderType = pending.FolderType
            };
            lock (_pendingLock)
                _previewMisses.Remove(key);
        }
    }

    private PendingNodeImageAssignment? TakeAssignment()
    {
        lock (_pendingLock)
        {
            if (_disposed || _pendingAssignments.Count == 0)
                return null;
            PendingNodeImageAssignment assignment = _pendingAssignments[0];
            _pendingAssignments.RemoveAt(0);
            return assignment;
        }
    }

    private PendingNodeImagePreview? TakePreview()
    {
        lock (_pendingLock)
        {
            if (_disposed || _pendingPreviews.Count == 0)
                return null;
            PendingNodeImagePreview preview = _pendingPreviews[0];
            _pendingPreviews.RemoveAt(0);
            return preview;
        }
    }

    public void DrainDialogs()
    {
        if (_disposed) return;
        string?                 path   = _pendingPickerPath;
        PendingNodeImagePicker? picker = _pendingPicker;
        _pendingPickerPath = null;
        _pendingPicker     = null;
        if (!string.IsNullOrEmpty(path) && picker is not null)
        {
            RouteImagePath(path, picker.Workflow, picker.Node, picker.PinName);
        }
    }

    // Single typed entrypoint — the legacy string-typed convenience overload
    // was a python-port residue and had no callers. Drop the conversion hop.
    public void RouteImagePath(
        string path,
        WorkflowId? workflow = null,
        NodeKey? node = null,
        string? pinName = null,
        bool forceNewTab = false)
    {
        if (_disposed) return;
        (WorkflowId Workflow, NodeKey Node, string PinName)? target;
        if (workflow is { } workflowId && node is { } nodeKey && !string.IsNullOrEmpty(pinName))
        {
            target = (workflowId, nodeKey, pinName);
        } else
        {
            target = EnsureTarget(path, forceNewTab);
        }
        if (target is not { } resolved) return;

        log.TraceEvent(
            "workflow.media.routed",
            $"workflow={resolved.Workflow} node={resolved.Node} "
            + $"pin_name={resolved.PinName} path={path} new_tab={forceNewTab}");
        RequestAssignment(
            resolved.Workflow,
            resolved.Node,
            resolved.PinName,
            path);
    }

    private string? ImageInputPinName(WorkflowGraph workflow, NodeKey node)
    {
        GraphNode? graphNode = workflow.GetNode(node);
        if (graphNode is null) return null;
        NodeDef? tdef = ResolveNodeDef(workflow, graphNode.typeId);
        if (tdef is null) return null;
        foreach (PinDef pin in tdef.Inputs)
            if (string.Equals(pin.Name, "image", StringComparison.OrdinalIgnoreCase))
                return pin.Name;
        foreach (PinDef pin in tdef.Inputs)
            if (pin.TypeName == "STRING" || pin.TypeName == "COMBO")
                return pin.Name;
        return null;
    }

    private NodeDef? ResolveNodeDef(WorkflowGraph workflow, NodeTypeKey type)
    {
        WorkflowTab? tab = workspace.Tabs.FirstOrDefault(tab => ReferenceEquals(tab.graph, workflow));
        return tab?.GetNodeDef(type) ?? schemas.GetNodeDef(type);
    }

    private (WorkflowId Workflow, NodeKey Node, string PinName)? SelectedLoadImageTarget()
    {
        WorkflowGraph? workflow   = activeTab?.graph;
        WorkflowId?    workflowId = activeWorkflowId;
        NodeKey?       node       = selectedNode;
        if (workflow is null || workflowId is not { } selectedWorkflow || node is null) return null;
        GraphNode? graphNode = workflow.GetNode(node.Value);
        string type = graphNode?.typeId ?? "";
        if (graphNode is null || !type.StartsWith("LoadImage", StringComparison.Ordinal)) return null;
        string? pinName = ImageInputPinName(workflow, node.Value);
        return pinName is null ? null : (selectedWorkflow, node.Value, pinName);
    }

    private (WorkflowId Workflow, NodeKey Node, string PinName)? EnsureTarget(string path, bool forceNewTab)
    {
        (WorkflowId Workflow, NodeKey Node, string PinName)? selected = SelectedLoadImageTarget();
        if (selected is not null && !forceNewTab) return selected;

        WorkflowId?    workflowId = activeWorkflowId;
        WorkflowGraph? workflow   = activeTab?.graph;
        if (workflow is null || workflowId is null || forceNewTab)
        {
            // Birth a new workflow tab named after the dropped image. The tab
            // owns its graph; this surface only adds the LoadImage node and
            // keeps the image path visible through the tab name.
            string name                          = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name)) name = "Workflow";
            WorkflowTab tab = workspace.AddTab();
            tab.Name = name;
            workspace.Activate(tab.ID);
            workflow   = tab.graph;
            workflowId = WorkflowId.From(tab.ID);
        }
        if (workflowId is not { } ensuredWorkflow) return null;

        GraphNode? node = WorkflowNodeFactory.AddNode(workflow, schemas, NodeTypeKey.New("LoadImage"), new Vec2(400.0f, 300.0f));
        if (node is null)
        {
            PushNotify("LoadImage node is unavailable on this server", 4.0);
            return null;
        }
        string? pinName = ImageInputPinName(workflow, node.id);
        if (pinName is null)
        {
            PushNotify("LoadImage node has no assignable image input", 4.0);
            return null;
        }
        return (ensuredWorkflow, node.id, pinName);
    }

    private void RequestAssignment(WorkflowId workflow, NodeKey node, string pinName, string sourcePath)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                (string ImagePath, string FolderType, byte[] ImageBytes)? result = await _net.UploadNodeImage(sourcePath);
                if (result is not { } upload) return;
                StageAssignment(workflow, node, pinName, upload.ImagePath, upload.ImageBytes, upload.FolderType);
            } catch (Exception e)
            {
                log.TraceEvent("workflow.media.upload_task_failed",
                    $"workflow={workflow} node={node} pin={pinName} path={sourcePath} error={e.GetType().Name}");
            }
        });
    }

    private void ApplyAssignment(PendingNodeImageAssignment assignment)
    {
        WorkflowTab?   tab   = workspace[assignment.Workflow];
        WorkflowGraph? model = tab?.graph;
        if (model is null) return;
        model.SetNodeParam(assignment.Node, assignment.PinName, new ComfyValue.Text(assignment.ImagePath));
        StagePreview(
            assignment.ImagePath,
            assignment.FolderType,
            assignment.ImageBytes);
        log.TraceEvent(
            "workflow.media.assigned",
            $"workflow={assignment.Workflow} node={assignment.Node} "
            + $"pin_name={assignment.PinName} image_path={assignment.ImagePath}");
        PushNotify($"Assigned {assignment.ImagePath} to {assignment.PinName}", 2.5);
    }

    private void PushNotify(string message, double duration) => notifier?.Push(message, duration);
}
