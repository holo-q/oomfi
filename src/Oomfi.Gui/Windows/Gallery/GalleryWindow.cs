namespace Oomfi.Gui.Windows.Gallery;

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
public sealed class GalleryWindow : BaseWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.gallery");

    private readonly GalleryScanner _scanner = new();
    private readonly ThumbnailLoader _loader = new();
    private readonly List<GalleryEntry> _entries = new();
    private int _selectedIndex = -1;
    private string _currentDirectory = "";

    /// <summary>Per-instance view state — thumbnail size, sort order, filename visibility.</summary>
    public GalleryWindowPrefs Prefs { get; } = new();

    public GalleryWindow(object app) : base(app, "Gallery")
    {
    }

    public override void GuiInside()
    {
        // TODO[integration]: toolbar (refresh, sort combo, size slider, filenames checkbox),
        // scanner/loader drain, thumbnail grid, selection, preview, metadata display,
        // drag-to-load workflow drop.
        ImGui.TextDisabled("Gallery: port in progress");
    }
}
