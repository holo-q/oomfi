namespace Oomfi.Platform;

/// <summary>
/// Own node-image preview custody and image-to-node assignment routing.
///
/// Separates "bytes" (pending previews/assignments on the async lane) from
/// "textures" (decoded and uploaded on the GUI thread) so the node image
/// widgets can stay host-agnostic. Also owns the native file-picker bridge
/// for drag-drop and the Browse button assignment flow.
/// </summary>
public sealed class NodeImageStore
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.node_image_store");

    public static readonly IReadOnlyList<(string label, string pattern)> ImageUploadFilters =
    [
        ("Image files", "*.png *.jpg *.jpeg *.webp *.bmp"),
        ("All files", "*")
    ];

    private readonly INotifier?          _notifier;
    private readonly NodeRegistry        _registry;
    private readonly IWorkflowWorkspace  _workspace;
    private readonly Func<string?>       _activeWorkflowId;
    private readonly Func<IWorkflowTab?> _activeWorkflow;
    private readonly Func<string?>       _selectedEditorNodeId;
    private readonly Func<int, string?>  _resolveGalleryDragPath;

    private IComfyMediaServer? _server;

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> _previews           = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewFetches     = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewMisses      = new();
    private readonly List<PendingNodeImagePreview>                                  _pendingPreviews    = new();
    private readonly List<PendingNodeImageAssignment>                               _pendingAssignments = new();
    private          PendingNodeImagePicker?                                        _pendingPicker;
    private          string?                                                        _pendingPickerPath;

    public NodeImageStore(
        INotifier? notifier,
        NodeRegistry registry,
        IWorkflowWorkspace workspace,
        Func<string?> activeWorkflowId,
        Func<IWorkflowTab?> activeWorkflow,
        Func<string?> selectedEditorNodeId,
        Func<int, string?> resolveGalleryDragPath,
        IComfyMediaServer? server = null)
    {
        _notifier               = notifier;
        _registry               = registry ?? throw new ArgumentNullException(nameof(registry));
        _workspace              = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _activeWorkflowId       = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
        _activeWorkflow         = activeWorkflow ?? throw new ArgumentNullException(nameof(activeWorkflow));
        _selectedEditorNodeId   = selectedEditorNodeId ?? throw new ArgumentNullException(nameof(selectedEditorNodeId));
        _resolveGalleryDragPath = resolveGalleryDragPath ?? throw new ArgumentNullException(nameof(resolveGalleryDragPath));
        _server                 = server;
    }

    public void BindServer(IComfyMediaServer server) => _server = server;

    public void ClearState()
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
        if (imagePath.Length == 0 || _server is null) return;
        (string folderType, string imagePath) key = (folderType, imagePath);
        if (_previews.ContainsKey(key) || _previewFetches.Contains(key) || _previewMisses.Contains(key))
            return;
        _previewFetches.Add(key);
        _ = _server.RequestNodeImagePreview(imagePath, folderType);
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
        string workflowId,
        string nodeId,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input")
    {
        _pendingAssignments.Add(new PendingNodeImageAssignment(
            workflowId, nodeId, pinName, imagePath, imageBytes, folderType));
    }

    public void OpenPicker(string nodeId, string pinName)
    {
        string? workflowId = _activeWorkflowId();
        if (workflowId is null) return;
        _pendingPicker     = new PendingNodeImagePicker(workflowId, nodeId, pinName);
        _pendingPickerPath = null;
        log.TraceEvent("node_images.picker.open", $"workflow={workflowId} node={nodeId} pin={pinName}");
    }

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId)
    {
        string? path = _resolveGalleryDragPath(dragId);
        if (path is null) return;
        string? workflowId = _activeWorkflowId();
        if (workflowId is null) return;
        RouteImagePath(path, workflowId, nodeId, pinName);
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
        string?                     path   = _pendingPickerPath;
        PendingNodeImagePicker? picker = _pendingPicker;
        _pendingPickerPath = null;
        _pendingPicker     = null;
        if (!string.IsNullOrEmpty(path) && picker is not null)
        {
            RouteImagePath(path, picker.WorkflowId, picker.NodeId, picker.PinName);
        }
    }

    public void RouteImagePath(
        string path,
        string? workflowId = null,
        string? nodeId = null,
        string? pinName = null,
        bool forceNewTab = false)
    {
        (string WorkflowId, string NodeId, string PinName)? target;
        if (!string.IsNullOrEmpty(workflowId) && !string.IsNullOrEmpty(nodeId) && !string.IsNullOrEmpty(pinName))
        {
            target = (workflowId, nodeId, pinName);
        }
        else
        {
            target = EnsureTarget(path, forceNewTab);
        }
        if (target is null) return;

        log.TraceEvent(
            "workflow.media.routed",
            $"workflow_id={target.Value.WorkflowId} node_id={target.Value.NodeId} "
            + $"pin_name={target.Value.PinName} path={path} new_tab={forceNewTab}");
        RequestAssignment(
            target.Value.WorkflowId,
            target.Value.NodeId,
            target.Value.PinName,
            path);
    }

    private string? ImageInputPinName(WorkflowGraph workflow, string nodeId)
    {
        GraphNode? node = workflow.GetNode(nodeId);
        if (node is null) return null;
        NodeTypeDef? tdef = workflow.GetNodeType(node.typeId);
        if (tdef is null) return null;
        foreach (PinDef pin in tdef.Inputs)
            if (string.Equals(pin.Name, "image", StringComparison.OrdinalIgnoreCase))
                return pin.Name;
        foreach (PinDef pin in tdef.Inputs)
            if (pin.TypeName == "STRING" || pin.TypeName == "COMBO")
                return pin.Name;
        return null;
    }

    private (string WorkflowId, string NodeId, string PinName)? SelectedLoadImageTarget()
    {
        WorkflowGraph? workflow   = _activeWorkflow()?.Workflow;
        string?        workflowId = _activeWorkflowId();
        string?        nodeId     = _selectedEditorNodeId();
        if (workflow is null || workflowId is null || nodeId is null) return null;
        GraphNode? node = workflow.GetNode(nodeId);
        if (node is null || !node.typeId.StartsWith("LoadImage", StringComparison.Ordinal)) return null;
        string? pinName = ImageInputPinName(workflow, nodeId);
        return pinName is null ? null : (workflowId, nodeId, pinName);
    }

    private (string WorkflowId, string NodeId, string PinName)? EnsureTarget(string path, bool forceNewTab)
    {
        (string WorkflowId, string NodeId, string PinName)? selected = SelectedLoadImageTarget();
        if (selected is not null && !forceNewTab) return selected;

        string?            workflowId = _activeWorkflowId();
        WorkflowGraph? workflow   = _activeWorkflow()?.Workflow;
        IWorkflowTab?  tab        = _workspace.Active;
        if (workflow is null || workflowId is null || forceNewTab)
        {
            string name                             = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name)) name = "Workflow";
            tab        = _workspace.Create(name, new WorkflowGraph(_registry));
            workflow   = tab.Workflow;
            workflowId = tab.ID;
        }
        if (workflow is null || workflowId is null) return null;

        GraphNode? node = workflow.AddNode("LoadImage", new Vec2(400.0f, 300.0f));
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
        return (workflowId, node.id, pinName);
    }

    private void RequestAssignment(string workflowId, string nodeId, string pinName, string sourcePath)
    {
        if (_server is null) return;
        _ = _server.UploadNodeImageAssignment(workflowId, nodeId, pinName, sourcePath);
    }

    private void ApplyAssignment(PendingNodeImageAssignment assignment)
    {
        IWorkflowTab?  tab   = _workspace.FindById(assignment.WorkflowId);
        WorkflowGraph? model = tab?.Workflow;
        if (model is null) return;
        model.SetNodeParam(assignment.NodeId, assignment.PinName, new ComfyValue.Text(assignment.ImagePath));
        _previewMisses.Remove((assignment.FolderType, assignment.ImagePath));
        _pendingPreviews.Add(new PendingNodeImagePreview(
            assignment.ImagePath,
            assignment.FolderType,
            assignment.ImageBytes));
        log.TraceEvent(
            "workflow.media.assigned",
            $"workflow_id={assignment.WorkflowId} node_id={assignment.NodeId} "
            + $"pin_name={assignment.PinName} image_path={assignment.ImagePath}");
        PushNotify($"Assigned {assignment.ImagePath} to {assignment.PinName}", 2.5);
    }

    private void PushNotify(string message, double duration) => _notifier?.Push(message, duration);
}
