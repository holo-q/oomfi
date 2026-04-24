namespace Oomfi;

/// <summary>
/// Gallery window — dockable browse surface for on-disk image directories.
///
/// Full port of <c>oomfi/windows/gallery/gallery_window.py</c> (~900 lines).
/// Skeleton only — the window hosts a <see cref="GalleryScanner"/>,
/// <see cref="ThumbnailLoader"/>, their GUI-thread drain and upload cycle,
/// selection, sort toolbar, filename toggle, and drop-into-canvas to load
/// a workflow from PNG metadata.
///
/// TODO[integration]: full port needed — depends on TextureStore (Oomfi.Gui.GuiSurfaces.TextureStore below),
/// OomfiApp (W14) for .Prefs / .Workspace / .WindowSet, and vibekit's
/// BaseWindow docking/layout machinery.
/// </summary>
public sealed class GalleryWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.gallery");

    private readonly GalleryScanner     _scanner          = new();
    private readonly ThumbnailLoader    _loader           = new();
    private readonly List<GalleryEntry> _entries          = new();
    private          int                _selectedIndex    = -1;
    private          string             _currentDirectory = "";

    /// <summary>
    /// Per-instance view state — thumbnail size, sort order, filename
    /// visibility. In-memory only today; plumbing through
    /// <see cref="BaseWindow.CaptureLayoutState"/> / RestoreLayoutState
    /// is the next step to make these travel with the active layout preset.
    /// </summary>
    public GalleryWindowPrefs Prefs { get; } = new();

    /// <summary>
    /// Drag-id → gallery entry map. Populated each frame as thumbnails are
    /// rendered and the dnd source sets a small int payload; AppWindowSet
    /// resolves the payload back to a filesystem path via <see cref="ResolveDrag"/>.
    /// </summary>
    private readonly Dictionary<int, GalleryEntry> _dragMap = new();

    /// <summary>
    /// Host-supplied callback fired when the user picks "load workflow"
    /// on a gallery entry carrying embedded ComfyUI metadata. Port of
    /// Python <c>on_load_workflow: Callable[[Path], None] | None</c>.
    /// OomfiApp wires this to <c>WorkflowFileOps.OpenFromPng</c>.
    /// </summary>
    public Action<string>? OnLoadWorkflow { get; set; }

    public override string  Title => "Gallery";
    public override string? Icon  => null;

    public GalleryWindow(OomfiApp app) : base(app) { }

    /// <summary>
    /// Resolve an integer drag payload back to its <see cref="GalleryEntry"/>.
    /// Port of Python <c>resolve_drag(drag_id)</c>. Consumers (AppWindowSet →
    /// NodeImageStore) read the entry's <c>Path</c> to stage an assignment.
    /// </summary>
    public GalleryEntry? ResolveDrag(int dragId) =>
        _dragMap.TryGetValue(dragId, out GalleryEntry? e) ? e : null;

    public override void GUI_Inside()
    {
        // TODO[integration]: toolbar (refresh, sort combo, size slider, filenames checkbox),
        // scanner/loader drain, thumbnail grid, selection, preview, metadata display,
        // drag-to-load workflow drop.
        ig.TextDisabled("Gallery: port in progress");
    }
}
