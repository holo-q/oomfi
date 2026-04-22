namespace Oomfi.Gui.Windows.Nodes;

/// <summary>
/// Nodes window — hosts vibekit's NodeEditorWidget + node palette sidebar.
///
/// The central node graph editing window. Contains:
///   - A NodeEditorWidget that renders the interactive node graph
///   - A collapsible sidebar with node palette (category tree + fuzzy search)
///   - Canvas-chrome routing for the shared top toolbar actor and queue placement
///
/// Multi-tab support:
///   A single NodeEditorWidget is reused across workflow tabs. On tab switch
///   the outgoing camera/selection is stashed as an EditorSessionState, the
///   model is swapped (rebuilding the editor context), and the incoming
///   state is restored. Tab state survives layout bounces and process
///   restarts.
///
/// Inherits from CanvasWindow for the dock header gizmo button and
/// GizmoManager integration. The canvas lifecycle is handled by
/// NodeEditorWidget internally — CanvasWindow's canvas/tools are unused.
///
/// Lifecycle:
///   1. OomfiApp creates NodeEditorWindow(app)
///   2. App bootstraps workflow tabs immediately, even before registry hydrate
///   3. App calls ActivateTab(tab) for each workflow tab
///   4. Each frame: GuiInside() renders gizmo button + toolbar + widget
///   5. Destroy() cleans up editor contexts only on true teardown
///
/// Closing the docked Nodes window as part of a layout switch is not
/// teardown. The widget stays alive so bouncing between Bench and Nodes
/// preserves editor identity, camera, and selection instead of coming back
/// amnesiac and pretending the app is "waiting for server connection".
///
/// Python class was <c>NodesWindow</c>; here renamed to
/// <c>NodeEditorWindow</c> to match the filename convention and the
/// assignment spec.
///
/// TODO[integration]: CanvasWindow base, NodeEditorWidget, INodeGraph,
///                    NodeTypeDef, NodeRenderDelegate, EditorSessionState,
///                    UndoStack, PaletteProvider, CanvasTransform,
///                    GizmoContext — all from Vibekit.* (W1-W11).
/// </summary>
public sealed class NodeEditorWindow : BaseWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.nodes.editor");

    // Palette sidebar width — wide enough for long ComfyUI node names
    // like 'KSamplerAdvanced' without truncation.
    private const float PaletteWidth = 230.0f;

    private object? _widget;                   // TODO[integration]: NodeEditorWidget (W9)
    private string _activeTabId = "";
    private readonly Dictionary<string, object> _tabSessions = new();

    private string _searchText = "";
    private bool _showPalette = true;
    private CategoryNode? _catTree;

    private object? _delegate;                 // TODO[integration]: NodeRenderDelegate (W9)
    private object? _fontSource;
    private readonly Dictionary<string, object> _layoutEditorSessions = new();

    /// <summary>
    /// Gallery drag-to-load callback — wired by OomfiApp to load a workflow
    /// from a PNG file dropped onto the canvas.
    /// </summary>
    public Action<int>? OnGalleryDrop { get; set; }

    public NodeEditorWindow(object app) : base(app, "Nodes")
    {
    }

    // ── Tab management — single reusable widget, state stashed per tab ──

    public object? ActiveWidget => _widget;

    public bool ShowPalette => _showPalette;
    public void SetPaletteVisible(bool value) => _showPalette = value;

    /// <summary>
    /// Switch to (or create) the editor widget for a workflow tab.
    ///
    /// On tab switch the outgoing camera/selection is stashed, the model is
    /// swapped (rebuilding the editor context), and the incoming state is
    /// restored. <paramref name="restoreState"/> suppresses the first-frame
    /// fit-to-content so the camera lands where it was.
    /// </summary>
    public void ActivateTab(
        string tabId,
        object model,
        object? @delegate = null,
        object? undo = null,
        object? restoreState = null)
    {
        // TODO[integration]: full port needs NodeEditorWidget, EditorSessionState, UndoStack.
        _activeTabId = tabId;
        _catTree = BuildCategoryTree(model);
    }

    public void SetModel(object model)
    {
        // TODO[integration]
    }

    public override void GuiInside()
    {
        // TODO[integration]: canvas chrome routing, toolbar, palette, widget draw.
    }

    private static CategoryNode? BuildCategoryTree(object model)
    {
        // TODO[integration]: iterate INodeGraph.node_types(), split by '/'.
        return null;
    }

    /// <summary>
    /// Recursive tree node for organizing categories.
    ///
    /// ComfyUI categories use '/' as separator (e.g. 'image/transform').
    /// This builds a tree so the palette shows nested tree_node() menus
    /// rather than a flat list of hundreds of categories.
    /// </summary>
    public sealed class CategoryNode
    {
        public string Name { get; init; } = "";
        public Dictionary<string, CategoryNode> Children { get; } = new();
        public List<object> Types { get; } = new(); // NodeTypeDef
    }
}

/// <summary>Layout state captured between window lifecycles.</summary>
public sealed record NodesWindowLayoutState;
