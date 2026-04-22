namespace Oomfi.Gui.GuiSurfaces;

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

    // TODO[integration]: DrainPreviews / DrainAssignments / pick/drop routing.
}
