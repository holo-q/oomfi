namespace Oomfi.Platform;

public sealed class NodeImageStore
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.node_image_store");

    public static readonly IReadOnlyList<(string label, string pattern)> ImageUploadFilters =
    [
        ("Image files", "*.png *.jpg *.jpeg *.webp *.bmp"),
        ("All files", "*")
    ];

    public INotifier? notifier;

    // public readonly Func<WorkflowId?>  getActiveWorkflow;
    // public readonly Func<WorkflowTab?> getActiveWorkflow;
    // public readonly Func<string?>      getSelectedEditorNodeId;
    // public readonly Func<int, string?> getGalleryDragPath;

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> _previews           = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewFetches     = new();
    private readonly HashSet<(string FolderType, string Path)>                      _previewMisses      = new();
    private readonly List<PendingNodeImagePreview>                                  _pendingPreviews    = new();
    private readonly List<PendingNodeImageAssignment>                               _pendingAssignments = new();

    private PendingNodeImagePicker? _pendingPicker;
    private string?                 _pendingPickerPath;

    public NodeImageStore(Func<string?> getActiveWorkflowId,
                          Func<WorkspaceTab?> getActiveWorkflow,
                          Func<string?> getSelectedEditorNodeId,
                          Func<int, string?> getGalleryDragPath)
    {
        // this.getActiveWorkflowId     = getActiveWorkflowId;
        // this.getActiveWorkflow       = getActiveWorkflow;
        // this.getSelectedEditorNodeId = getSelectedEditorNodeId;
        // this.getGalleryDragPath      = getGalleryDragPath;
    }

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
        if (WorkflowId.FromNullable(getActiveWorkflowId()) is not { } workflow) return;
        NodeId node = NodeId.From(nodeId);
        _pendingPicker     = new PendingNodeImagePicker(workflow, node, pinName);
        _pendingPickerPath = null;
        log.TraceEvent("node_images.picker.open", $"workflow={workflow} node={node} pin={pinName}");
    }

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId)
    {
        string? path = getGalleryDragPath(dragId);
        if (path is null) return;
        if (WorkflowId.FromNullable(getActiveWorkflowId()) is not { } workflow) return;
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

    public void RouteImagePath(
        string path,
        string? workflow = null,
        string? nodeId = null,
        string? pinName = null,
        bool forceNewTab = false) =>
        RouteImagePath(
            path,
            WorkflowId.FromNullable(workflow),
            NodeId.FromNullable(nodeId),
            pinName,
            forceNewTab);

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

    private (WorkflowId Workflow, NodeId Node, string PinName)? SelectedLoadImageTarget()
    {
        WorkflowGraph? workflow = getActiveWorkflow()?.Workflow;
        WorkflowId?    workflowId = WorkflowId.FromNullable(getActiveWorkflowId());
        string?        nodeId   = getSelectedEditorNodeId();
        if (workflow is null || workflowId is not { } selectedWorkflow || nodeId is null) return null;
        GraphNode? node = workflow.GetNode(nodeId);
        if (node is null || !node.typeId.StartsWith("LoadImage", StringComparison.Ordinal)) return null;
        string? pinName = ImageInputPinName(workflow, nodeId);
        return pinName is null ? null : (selectedWorkflow, NodeId.From(nodeId), pinName);
    }

    private (WorkflowId Workflow, NodeId Node, string PinName)? EnsureTarget(string path, bool forceNewTab)
    {
        (WorkflowId Workflow, NodeId Node, string PinName)? selected = SelectedLoadImageTarget();
        if (selected is not null && !forceNewTab) return selected;

        WorkflowId?    workflowId = WorkflowId.FromNullable(getActiveWorkflowId());
        WorkflowGraph? workflow = getActiveWorkflow()?.Workflow;
        WorkspaceTab?  tab      = workspace.Active;
        if (workflow is null || workflowId is null || forceNewTab)
        {
            string name                          = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name)) name = "Workflow";
            tab      = workspace.Create(name, new WorkflowGraph(schemas));
            workflow = tab.Workflow;
            workflowId = WorkflowId.From(tab.ID);
        }
        if (workflow is null || workflowId is not { } ensuredWorkflow) return null;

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
        return (ensuredWorkflow, NodeId.From(node.id), pinName);
    }

    private void RequestAssignment(WorkflowId workflow, NodeId node, string pinName, string sourcePath)
    {
        if (_server is null) return;
        _ = _server.UploadNodeImageAssignment(workflow, node, pinName, sourcePath);
    }

    private void ApplyAssignment(PendingNodeImageAssignment assignment)
    {
        WorkspaceTab?  tab   = workspace.FindById(assignment.Workflow);
        WorkflowGraph? model = tab?.Workflow;
        if (model is null) return;
        model.SetNodeParam(assignment.Node, assignment.PinName, new ComfyValue.Text(assignment.ImagePath));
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
