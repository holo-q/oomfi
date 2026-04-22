namespace Oomfi.Platform;

/// <summary>
/// Own node-image preview custody and image-to-node assignment routing.
///
/// Separates "bytes" (pending previews/assignments on the async lane) from
/// "textures" (decoded and uploaded on the GUI thread) so the node image
/// widgets can stay host-agnostic. Also owns the native file-picker bridge
/// for drag-drop and the Browse button assignment flow.
///
/// TODO[integration]: AppNet (W14), NodeRegistry (W12), AppWorkspace (W14),
/// WorkflowGraph (W13), Notifier (vibekit).
///
/// Full port needed — ~326 lines covering the preview decode/fetch loop,
/// pending assignment draining, gallery drag resolution, and picker bridging.
/// </summary>
public sealed class NodeImageStore
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.node_image_store");

    public static readonly IReadOnlyList<(string Label, string Pattern)> ImageUploadFilters =
    [
        ("Image files", "*.png *.jpg *.jpeg *.webp *.bmp"),
        ("All files", "*"),
    ];

    // TODO[integration]: dependency-injected collaborators.
    private object? _server;

    private readonly Dictionary<(string FolderType, string Path), NodeImagePreview> _previews = new();
    private readonly HashSet<(string FolderType, string Path)> _previewFetches = new();
    private readonly HashSet<(string FolderType, string Path)> _previewMisses = new();
    private readonly List<PendingNodeImagePreview> _pendingPreviews = new();
    private readonly List<PendingNodeImageAssignment> _pendingAssignments = new();
    private PendingNodeImagePicker? _pendingPicker;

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
        _ = (notifier, registry, workspace, activeWorkflowId, activeWorkflow,
             selectedEditorNodeId, resolveGalleryDragPath);
        _server = server;
    }

    public void BindServer(object server) => _server = server;

    public void ClearState()
    {
        _pendingPreviews.Clear();
        _pendingAssignments.Clear();
        _pendingPicker = null;
        // TODO[integration]: release_texture on each preview.
        _previews.Clear();
        _previewFetches.Clear();
        _previewMisses.Clear();
    }

    public NodeImagePreview? Preview(string imagePath, string folderType = "input") =>
        _previews.TryGetValue((folderType, imagePath), out var p) ? p : null;

    public void RequestPreview(string imagePath, string folderType = "input")
    {
        // TODO[integration]: dispatch server.fetch_view for the pin's input folder.
    }

    // ── Async-lane staging API ─────────────────────────────────────────────
    //
    // AppNet fetches bytes off-thread and hands them over via these methods.
    // The GUI thread later calls Drain() / DrainDialogs() to convert bytes
    // into textures and apply assignments. Keeping "bytes" and "textures"
    // separate keeps the node image widgets host-agnostic.

    /// <summary>
    /// Stage fetched preview bytes for GUI-thread decode on the next Drain().
    /// Port of Python <c>stage_preview(image_path, folder_type, image_bytes)</c>.
    /// Also clears the miss/fetch tracking for this key since the bytes arrived.
    /// </summary>
    public void StagePreview(string imagePath, string folderType, byte[] imageBytes)
    {
        var key = (folderType, imagePath);
        _pendingPreviews.Add(new PendingNodeImagePreview(imagePath, folderType, imageBytes));
        _previewMisses.Remove(key);
        _previewFetches.Remove(key);
        _trace.TraceEvent("node_images.preview.staged",
            $"path={imagePath} folder={folderType} bytes={imageBytes.Length}");
    }

    /// <summary>
    /// Record that a requested preview came back empty — server has no image
    /// at this path yet. Subsequent RequestPreview calls for the same key
    /// short-circuit until the workflow executes and produces bytes.
    /// Port of Python <c>note_preview_missing</c>.
    /// </summary>
    public void NotePreviewMissing(string imagePath, string folderType)
    {
        var key = (folderType, imagePath);
        _previewMisses.Add(key);
        _previewFetches.Remove(key);
        _trace.TraceEvent("node_images.preview.missing",
            $"path={imagePath} folder={folderType}");
    }

    /// <summary>
    /// Stage an uploaded image to be wired into (workflow, node, pin) on the
    /// next GUI-thread Drain(). Port of Python <c>stage_assignment</c>.
    /// </summary>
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
        _trace.TraceEvent("node_images.assignment.staged",
            $"workflow={workflowId} node={nodeId} pin={pinName} path={imagePath}");
    }

    /// <summary>
    /// GUI-thread drain: apply staged assignments and decode preview bytes
    /// into textures. Invoked once per frame by OomfiApp's event-handler
    /// pump. Port of Python <c>drain</c>.
    ///
    /// TODO[integration]: actual JPEG decode + texture upload lands with
    /// the TextureStore wiring. For now we clear the queues so the caller
    /// loop does not pile up forever.
    /// </summary>
    public void Drain()
    {
        if (_pendingAssignments.Count == 0 && _pendingPreviews.Count == 0) return;
        _trace.TraceEvent("node_images.drain",
            $"assignments={_pendingAssignments.Count} previews={_pendingPreviews.Count}");
        // TODO[integration]: _apply_assignment + convert_jpeg_to_texture.
        _pendingAssignments.Clear();
        _pendingPreviews.Clear();
    }

    /// <summary>
    /// Flush any completed native-picker dialog results. Separate from
    /// <see cref="Drain"/> because the file-dialog bridge resolves on its
    /// own thread and needs a main-thread hop before touching workflow
    /// state. Port of Python <c>drain_dialogs</c>.
    /// </summary>
    public void DrainDialogs()
    {
        if (_pendingPicker is null) return;
        // TODO[integration]: dispatch picker -> RouteImagePath once the
        // native file dialog bridge lands.
        _pendingPicker = null;
        _trace.TraceEvent("node_images.picker.drained", "");
    }

    /// <summary>
    /// Route an image path to either an explicit (workflow, node, pin)
    /// assignment or the "load workflow on drop" fallback.
    /// Called from AppDndHandlers on file-drop and from the gallery drag
    /// flow. Port of Python <c>route_image_path</c>.
    /// </summary>
    public void RouteImagePath(
        string path,
        string? workflowId = null,
        string? nodeId = null,
        string? pinName = null,
        bool forceNewTab = false)
    {
        // TODO[integration]: when (workflowId, nodeId, pinName) missing, call
        // _ensure_target to pick an auto-target via active workflow introspection.
        _trace.TraceEvent("node_images.route",
            $"path={path} workflow={workflowId ?? "<auto>"} node={nodeId ?? "<auto>"} " +
            $"pin={pinName ?? "<auto>"} new_tab={forceNewTab}");
    }
}
