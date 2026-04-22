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
    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.node_image_store");

    public static readonly IReadOnlyList<(string Label, string Pattern)> ImageUploadFilters =
    [
        ("Image files", "*.png *.jpg *.jpeg *.webp *.bmp"),
        ("All files", "*"),
    ];

    private readonly object? notifier;
    private readonly object registry;
    private readonly object workspace;
    private readonly Func<string?> activeWorkflowId;
    private readonly Func<object?> activeWorkflow;
    private readonly Func<string?> selectedEditorNodeId;
    private readonly Func<int, string?> resolveGalleryDragPath;
    private object? server;

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> previews = new();
    private readonly HashSet<(string FolderType, string Path)> previewFetches = new();
    private readonly HashSet<(string FolderType, string Path)> previewMisses = new();
    private readonly List<PendingNodeImagePreview> pendingPreviews = new();
    private readonly List<PendingNodeImageAssignment> pendingAssignments = new();
    private PendingNodeImagePicker? pendingPicker;
    private string? pendingPickerPath;

    public NodeImageStore(
        object? notifier,
        object registry,
        object workspace,
        Func<string?> activeWorkflowId,
        Func<object?> activeWorkflow,
        Func<string?> selectedEditorNodeId,
        Func<int, string?> resolveGalleryDragPath,
        object? server = null)
    {
        this.notifier = notifier;
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        this.activeWorkflowId = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
        this.activeWorkflow = activeWorkflow ?? throw new ArgumentNullException(nameof(activeWorkflow));
        this.selectedEditorNodeId = selectedEditorNodeId ?? throw new ArgumentNullException(nameof(selectedEditorNodeId));
        this.resolveGalleryDragPath = resolveGalleryDragPath ?? throw new ArgumentNullException(nameof(resolveGalleryDragPath));
        this.server = server;
    }

    public void BindServer(object server) => this.server = server;

    public void ClearState()
    {
        pendingPreviews.Clear();
        pendingAssignments.Clear();
        pendingPicker = null;
        pendingPickerPath = null;
        foreach (var preview in previews.Values)
        {
            TextureLoading.ReleaseTexture(checked((int)preview.TextureId));
        }
        previews.Clear();
        previewFetches.Clear();
        previewMisses.Clear();
    }

    public NodeImagePreview? Preview(string imagePath, string folderType = "input") =>
        previews.TryGetValue((folderType, imagePath), out var p) ? p : null;

    public void RequestPreview(string imagePath, string folderType = "input")
    {
        imagePath = (imagePath ?? string.Empty).Trim();
        if (imagePath.Length == 0 || server is null) return;
        var key = (folderType, imagePath);
        if (previews.ContainsKey(key) || previewFetches.Contains(key) || previewMisses.Contains(key))
            return;
        previewFetches.Add(key);
        Invoke(server, "RequestNodeImagePreview", [imagePath, folderType]);
    }

    public void NotePreviewMissing(string imagePath, string folderType)
    {
        var key = (folderType, imagePath);
        previewMisses.Add(key);
        previewFetches.Remove(key);
    }

    public void StagePreview(string imagePath, string folderType, byte[] imageBytes)
    {
        var key = (folderType, imagePath);
        pendingPreviews.Add(new PendingNodeImagePreview(imagePath, folderType, imageBytes));
        previewMisses.Remove(key);
        previewFetches.Remove(key);
    }

    public void StageAssignment(
        string workflowId,
        string nodeId,
        string pinName,
        string imagePath,
        byte[] imageBytes,
        string folderType = "input")
    {
        pendingAssignments.Add(new PendingNodeImageAssignment(
            workflowId, nodeId, pinName, imagePath, imageBytes, folderType));
    }

    public void OpenPicker(string nodeId, string pinName)
    {
        var workflowId = activeWorkflowId();
        if (workflowId is null) return;
        pendingPicker = new PendingNodeImagePicker(workflowId, nodeId, pinName);
        pendingPickerPath = null;
        trace.TraceEvent("node_images.picker.open", $"workflow={workflowId} node={nodeId} pin={pinName}");
    }

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId)
    {
        var path = resolveGalleryDragPath(dragId);
        if (path is null) return;
        var workflowId = activeWorkflowId();
        if (workflowId is null) return;
        RouteImagePath(path, workflowId: workflowId, nodeId: nodeId, pinName: pinName);
    }

    public void Drain()
    {
        while (pendingAssignments.Count > 0)
        {
            var assignment = pendingAssignments[0];
            pendingAssignments.RemoveAt(0);
            ApplyAssignment(assignment);
        }

        while (pendingPreviews.Count > 0)
        {
            var pending = pendingPreviews[0];
            pendingPreviews.RemoveAt(0);
            var (textureId, width, height) = TextureLoading.ConvertJpegToTexture(pending.ImageBytes);
            var key = (pending.FolderType, pending.ImagePath);
            if (previews.TryGetValue(key, out var existing) && existing.TextureId != textureId)
            {
                TextureLoading.ReleaseTexture(checked((int)existing.TextureId));
            }
            previews[key] = new NodeImagePreview
            {
                TextureId = checked((uint)textureId),
                Width = width,
                Height = height,
                ImagePath = pending.ImagePath,
                FolderType = pending.FolderType,
            };
            previewMisses.Remove(key);
        }
    }

    public void DrainDialogs()
    {
        var path = pendingPickerPath;
        var picker = pendingPicker;
        pendingPickerPath = null;
        pendingPicker = null;
        if (!string.IsNullOrEmpty(path) && picker is not null)
        {
            RouteImagePath(path, workflowId: picker.WorkflowId, nodeId: picker.NodeId, pinName: picker.PinName);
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

        trace.TraceEvent(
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
        var node = workflow.GetNode(nodeId);
        if (node is null) return null;
        var tdef = workflow.GetNodeType(node.typeId);
        if (tdef is null) return null;
        foreach (var pin in tdef.Inputs)
            if (string.Equals(pin.Name, "image", StringComparison.OrdinalIgnoreCase))
                return pin.Name;
        foreach (var pin in tdef.Inputs)
            if (pin.TypeName == "STRING" || pin.TypeName == "COMBO")
                return pin.Name;
        return null;
    }

    private (string WorkflowId, string NodeId, string PinName)? SelectedLoadImageTarget()
    {
        var workflow = activeWorkflow() as WorkflowGraph;
        var workflowId = activeWorkflowId();
        var nodeId = selectedEditorNodeId();
        if (workflow is null || workflowId is null || nodeId is null) return null;
        var node = workflow.GetNode(nodeId);
        if (node is null || !node.typeId.StartsWith("LoadImage", StringComparison.Ordinal)) return null;
        var pinName = ImageInputPinName(workflow, nodeId);
        return pinName is null ? null : (workflowId, nodeId, pinName);
    }

    private (string WorkflowId, string NodeId, string PinName)? EnsureTarget(string path, bool forceNewTab)
    {
        var selected = SelectedLoadImageTarget();
        if (selected is not null && !forceNewTab) return selected;

        var workflowId = activeWorkflowId();
        var workflow = activeWorkflow() as WorkflowGraph;
        object? tab = GetProperty(workspace, "Active");
        if (workflow is null || workflowId is null || forceNewTab)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name))
                name = Invoke(workspace, "GenerateNextName", []) as string ?? "Workflow";
            tab = Invoke(
                workspace,
                "Create",
                [name, new WorkflowGraph(Registry()), null, null, null, string.Empty, null]);
            workflow = GetProperty(tab, "Workflow") as WorkflowGraph;
            workflowId = GetProperty(tab, "Id") as string;
        }
        if (workflow is null || workflowId is null) return null;

        var node = workflow.AddNode("LoadImage", new Vec2(400.0f, 300.0f));
        if (node is null)
        {
            PushNotify("LoadImage node is unavailable on this server", 4.0);
            return null;
        }
        var pinName = ImageInputPinName(workflow, node.id);
        if (pinName is null)
        {
            PushNotify("LoadImage node has no assignable image input", 4.0);
            return null;
        }
        return (workflowId, node.id, pinName);
    }

    private void RequestAssignment(string workflowId, string nodeId, string pinName, string sourcePath)
    {
        if (server is null) return;
        Invoke(server, "UploadNodeImageAssignment", [workflowId, nodeId, pinName, sourcePath]);
    }

    private void ApplyAssignment(PendingNodeImageAssignment assignment)
    {
        var tab = Invoke(workspace, "GetTab", [assignment.WorkflowId]);
        var model = GetProperty(tab, "Workflow") as WorkflowGraph;
        if (model is null) return;
        model.SetNodeParam(assignment.NodeId, assignment.PinName, assignment.ImagePath);
        previewMisses.Remove((assignment.FolderType, assignment.ImagePath));
        pendingPreviews.Add(new PendingNodeImagePreview(
            assignment.ImagePath,
            assignment.FolderType,
            assignment.ImageBytes));
        trace.TraceEvent(
            "workflow.media.assigned",
            $"workflow_id={assignment.WorkflowId} node_id={assignment.NodeId} "
            + $"pin_name={assignment.PinName} image_path={assignment.ImagePath}");
        PushNotify($"Assigned {assignment.ImagePath} to {assignment.PinName}", 2.5);
    }

    private NodeRegistry Registry()
    {
        if (registry is NodeRegistry typed) return typed;
        throw new InvalidOperationException(
            "NodeImageStore requires Oomfi.Platform.NodeRegistry at construction.");
    }

    private void PushNotify(string message, double duration)
    {
        if (notifier is null) return;
        Invoke(notifier, "Push", [message, duration]);
    }

    private static object? GetProperty(object? target, string name)
    {
        if (target is null) return null;
        return target.GetType().GetProperty(name)?.GetValue(target);
    }

    private static object? Invoke(object target, string methodName, object?[] args)
    {
        var methods = target.GetType().GetMethods();
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            if (method.Name != methodName) continue;
            var parameters = method.GetParameters();
            if (parameters.Length < args.Length) continue;
            var invokeArgs = new object?[parameters.Length];
            var compatible = true;
            for (var j = 0; j < parameters.Length; j++)
            {
                if (j < args.Length)
                {
                    invokeArgs[j] = args[j];
                    continue;
                }
                if (parameters[j].HasDefaultValue)
                {
                    invokeArgs[j] = parameters[j].DefaultValue;
                    continue;
                }
                compatible = false;
                break;
            }
            if (!compatible) continue;
            return method.Invoke(target, invokeArgs);
        }
        throw new InvalidOperationException(
            $"NodeImageStore requires {target.GetType().Name}.{methodName}; "
            + "ensure the Oomfi app media init hook passes the expected collaborator.");
    }
}
