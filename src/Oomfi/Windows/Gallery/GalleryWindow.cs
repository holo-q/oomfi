using Vibekit.Platform;

namespace Oomfi.Windows.Gallery;

/// <summary>
/// Gallery window — dockable browse window for on-disk image directories.
///
/// Full port of <c>oomfi/windows/gallery/gallery_window.py</c> (~900 lines).
/// Skeleton only — the window hosts a <see cref="GalleryScanner"/>,
/// <see cref="ThumbnailLoader"/>, their GUI-thread drain and upload cycle,
/// selection, sort toolbar, filename toggle, and drop-into-canvas to load
/// a workflow from PNG metadata.
///
/// Owns its own <see cref="Prefs"/> (durable scan paths) and
/// <see cref="State"/> (layout-scoped session state) — the previously
/// scattered <c>Oomfi.Prefs.GalleryPrefs</c> + sibling
/// <c>GalleryWindowPrefs</c> collapsed into nested types here so the
/// gallery owns the entire vocabulary that travels with it. Capture and
/// restore for <see cref="State"/> route through the
/// <see cref="BaseWindow{TPrefs, TState}"/> defaults; the
/// <c>prefs</c> view is a lazy <c>App.Prefs.Get&lt;Prefs&gt;()</c>
/// supplied by the base.
/// </summary>
public sealed class GalleryWindow : BaseWindow<GalleryWindow.Prefs, GalleryWindow.State>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.gallery");

    /// <summary>
    /// Durable, app-wide gallery preferences. Survives layout switches and
    /// cross-machine config sync — anything a user would expect to edit
    /// through a prefs window. Today this is just the scan directory list;
    /// per-instance view tuning (thumb size, sort, label toggle) lives on
    /// <see cref="State"/> so two Galleries in different layouts can
    /// diverge.
    ///
    /// Replaces the standalone <c>Oomfi.Prefs.GalleryPrefs</c> — owner
    /// is the window, not a free-floating prefs module.
    /// </summary>
    public sealed class Prefs : Vibekit.Platform.Storage.Prefs
    {
        /// <summary>
        /// Gallery scan directories. Plain data bag mutated in-place by
        /// settings UIs. Field (not property) so SectionSerializer keeps
        /// emitting the historical key shape across the serializer's
        /// property→field demotion path.
        /// </summary>
        public List<string> paths = [];
    }

    /// <summary>
    /// Layout-scoped Gallery state — travels with the active layout preset
    /// via <see cref="BaseWindow{TState}.CaptureLayoutState"/> /
    /// <c>RestoreLayoutState</c>. Two clusters live together because both
    /// are layout-shaped:
    ///
    ///   * Presentation/intent — the same Gallery serves filesystem
    ///     browsing in the Nodes layout and workflow-scoped artifact
    ///     history in Bench. <see cref="mode"/>,
    ///     <see cref="presentation"/>, <see cref="primaryAction"/>,
    ///     <see cref="shiftAction"/>, <see cref="loadEmbeddedWorkflowOnClick"/>,
    ///     <see cref="historyScope"/> match the Python
    ///     <c>GalleryWindowConfig</c> shape.
    ///   * View tuning — <see cref="thumbnailSize"/>,
    ///     <see cref="sortOrder"/>, <see cref="showFilenames"/> were the
    ///     old Python <c>GalleryWindowPrefs</c>. Folded into State because
    ///     they ride the layout, not the user-global config.
    /// </summary>
    public sealed class State
    {
        public string mode                        = "filesystem";
        public string presentation                = "grid";
        public string primaryAction               = "load_embedded_workflow_or_select";
        public string shiftAction                 = "lightbox";
        public bool   loadEmbeddedWorkflowOnClick = true;
        public string historyScope                = "active_workflow";

        public int    thumbnailSize = 128;
        public string sortOrder     = "newest";
        public bool   showFilenames = true;
    }

    private readonly GalleryScanner     _scanner          = new();
    private readonly ThumbnailLoader    _loader           = new();
    private readonly List<GalleryEntry> _entries          = new();
    private          int                _selectedIndex    = -1;
    private          string             _currentDirectory = "";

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

    public override string  Title      => "Gallery";
    public override string? Icon       => null;
    public override string  StorageKey => "Gallery";

    public GalleryWindow(AppKit app) : base(app) { }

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
