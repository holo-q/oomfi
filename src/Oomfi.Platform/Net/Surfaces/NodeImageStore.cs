using Vibekit.Core.Widgets;

namespace Oomfi.Platform;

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
public sealed class NodeImageStore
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

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> _previews           = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewFetches     = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewMisses      = new();
    private readonly List<PendingNodeImagePreview>                                  _pendingPreviews    = new();
    private readonly List<PendingNodeImageAssignment>                               _pendingAssignments = new();

    private PendingNodeImagePicker? _pendingPicker;
    private string?                 _pendingPickerPath;

    public NodeImageStore(ComfyNet net, NodeEditorWidget editor)
    {
        _net    = net;
        _editor = editor;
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
        _pendingPreviews.Clear();
        _pendingAssignments.Clear();
        _pendingPicker     = null;
        _pendingPickerPath = null;
        foreach (NodeImagePreview preview in _previews.Values)
        {
            TextureLoading.ReleaseTexture(checked((int)preview.TextureId));
        }
        _previews.Clear();
        _previewFetches.Clear();
        _previewMisses.Clear();
    }

    public NodeImagePreview? Preview(string imagePath, string folderType = "input") =>
        _previews.TryGetValue((folderType, imagePath), out NodeImagePreview? p) ? p : null;

    public void RequestPreview(string imagePath, string folderType = "input")
    {
        imagePath = (imagePath ?? string.Empty).Trim();
        if (imagePath.Length == 0) return;
        (string folderType, string imagePath) key = (folderType, imagePath);
        if (_previews.ContainsKey(key) || _previewFetches.Contains(key) || _previewMisses.Contains(key))
            return;
        _previewFetches.Add(key);
        _ = _net.RequestNodeImagePreview(imagePath, folderType);
    }

    public void NotePreviewMissing(string imagePath, string folderType)
    {
        (string folderType, string imagePath) key = (folderType, imagePath);
        _previewMisses.Add(key);
        _previewFetches.Remove(key);
    }

    public void StagePreview(string imagePath, string folderType, byte[] imageBytes)
    {
        (string folderType, string imagePath) key = (folderType, imagePath);
        _pendingPreviews.Add(new PendingNodeImagePreview(imagePath, folderType, imageBytes));
        _previewMisses.Remove(key);
        _previewFetches.Remove(key);
    }

    public void StageAssignment(
        string workflow,
        string nodeId,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input") =>
        StageAssignment(WorkflowId.From(workflow), NodeId.From(nodeId), pinName, imagePath, imageBytes, folderType);

    public void StageAssignment(
        WorkflowId workflow,
        NodeId node,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input")
    {
        _pendingAssignments.Add(new PendingNodeImageAssignment(
            workflow, node, pinName, imagePath, imageBytes, folderType));
    }

    public void OpenPicker(string nodeId, string pinName)
    {
        if (activeWorkflowId is not { } workflow) return;
        NodeId node = NodeId.From(nodeId);
        _pendingPicker     = new PendingNodeImagePicker(workflow, node, pinName);
        _pendingPickerPath = null;
        log.TraceEvent("node_images.picker.open", $"workflow={workflow} node={node} pin={pinName}");
    }

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId)
    {
        // galleryDragResolver is wired by whoever owns gallery drag state.
        // Null = no gallery active; drop is silently ignored (graceful).
        string? path = galleryDragResolver?.Invoke(dragId);
        if (path is null) return;
        if (activeWorkflowId is not { } workflow) return;
        RouteImagePath(path, workflow, NodeId.From(nodeId), pinName);
    }

    public void Drain()
    {
        while (_pendingAssignments.Count > 0)
        {
            PendingNodeImageAssignment assignment = _pendingAssignments[0];
            _pendingAssignments.RemoveAt(0);
            ApplyAssignment(assignment);
        }

        while (_pendingPreviews.Count > 0)
        {
            PendingNodeImagePreview pending = _pendingPreviews[0];
            _pendingPreviews.RemoveAt(0);
            (int textureId, int width, int height) = TextureLoading.ConvertJpegToTexture(pending.ImageBytes);
            (string FolderType, string ImagePath) key = (pending.FolderType, pending.ImagePath);
            if (_previews.TryGetValue(key, out NodeImagePreview? existing) && existing.TextureId != textureId)
            {
                TextureLoading.ReleaseTexture(checked((int)existing.TextureId));
            }
            _previews[key] = new NodeImagePreview
            {
                TextureId  = checked((uint)textureId),
                Width      = width,
                Height     = height,
                ImagePath  = pending.ImagePath,
                FolderType = pending.FolderType
            };
            _previewMisses.Remove(key);
        }
    }

    public void DrainDialogs()
    {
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
        NodeId? node = null,
        string? pinName = null,
        bool forceNewTab = false)
    {
        (WorkflowId Workflow, NodeId Node, string PinName)? target;
        if (workflow is { } workflowId && node is { } nodeId && !string.IsNullOrEmpty(pinName))
        {
            target = (workflowId, nodeId, pinName);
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
        NodeTypeDef? tdef = workflow.GetNodeType(graphNode.typeId);
        if (tdef is null) return null;
        foreach (PinDef pin in tdef.Inputs)
            if (string.Equals(pin.Name, "image", StringComparison.OrdinalIgnoreCase))
                return pin.Name;
        foreach (PinDef pin in tdef.Inputs)
            if (pin.TypeName == "STRING" || pin.TypeName == "COMBO")
                return pin.Name;
        return null;
    }

    private (WorkflowId Workflow, NodeId Node, string PinName)? SelectedLoadImageTarget()
    {
        WorkflowGraph? workflow   = activeTab?.graph;
        WorkflowId?    workflowId = activeWorkflowId;
        NodeKey?       node       = selectedNode;
        if (workflow is null || workflowId is not { } selectedWorkflow || node is null) return null;
        GraphNode? graphNode = workflow.GetNode(node.Value);
        string type = graphNode?.typeId ?? "";
        if (graphNode is null || !type.StartsWith("LoadImage", StringComparison.Ordinal)) return null;
        string? pinName = ImageInputPinName(workflow, node.Value);
        return pinName is null ? null : (selectedWorkflow, NodeId.From(node.Value), pinName);
    }

    private (WorkflowId Workflow, NodeId Node, string PinName)? EnsureTarget(string path, bool forceNewTab)
    {
        (WorkflowId Workflow, NodeId Node, string PinName)? selected = SelectedLoadImageTarget();
        if (selected is not null && !forceNewTab) return selected;

        WorkflowId?    workflowId = activeWorkflowId;
        WorkflowGraph? workflow   = activeTab?.graph;
        if (workflow is null || workflowId is null || forceNewTab)
        {
            // Birth a new workflow tab named after the dropped image. The base
            // Workspace<TTab>.AddTab() doesn't accept a pre-built graph yet
            // (Worker C is adding a Create overload); for now we let the tab's
            // MakeTab() build a fresh empty graph and rely on the LoadImage
            // node added below to make the tab useful. The dropped image
            // path is preserved as the tab name for orientation.
            string name                          = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name)) name = "Workflow";
            WorkflowTab tab = workspace.AddTab();
            tab.Name = name;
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
        return (ensuredWorkflow, NodeId.From(node.id), pinName);
    }

    private void RequestAssignment(WorkflowId workflow, NodeId node, string pinName, string sourcePath)
    {
        _ = _net.UploadNodeImageAssignment(workflow, node, pinName, sourcePath);
    }

    private void ApplyAssignment(PendingNodeImageAssignment assignment)
    {
        WorkflowTab?   tab   = workspace[assignment.Workflow];
        WorkflowGraph? model = tab?.graph;
        if (model is null) return;
        model.SetNodeParam(NodeKey.New(assignment.Node), assignment.PinName, new ComfyValue.Text(assignment.ImagePath));
        _previewMisses.Remove((assignment.FolderType, assignment.ImagePath));
        _pendingPreviews.Add(new PendingNodeImagePreview(
            assignment.ImagePath,
            assignment.FolderType,
            assignment.ImageBytes));
        log.TraceEvent(
            "workflow.media.assigned",
            $"workflow={assignment.Workflow} node={assignment.Node} "
            + $"pin_name={assignment.PinName} image_path={assignment.ImagePath}");
        PushNotify($"Assigned {assignment.ImagePath} to {assignment.PinName}", 2.5);
    }

    private void PushNotify(string message, double duration) => notifier?.Push(message, duration);
}
