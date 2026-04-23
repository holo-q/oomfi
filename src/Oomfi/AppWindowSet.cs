// Port of oomfi/app_window_set.py — owns the app's long-lived window handles
// plus expressive window surface used by other actors at runtime.

using Vibekit.Platform.Undo;

namespace Oomfi;

/// <summary>
/// Own the app's long-lived window handles and expressive window surface.
///
/// The app shell builds and wires windows because it already owns the
/// server, workspace, theme, prefs, and other collaborators. This actor
/// keeps the durable window handles plus the small public API other
/// actors need at runtime.
///
/// Window slots are plain typed fields — assign directly rather than going
/// through wrapper methods. The previous attach_* ceremony was pure
/// setattr residue that added no validation or side effects.
/// </summary>
public sealed class AppWindowSet
{
    private readonly Action<BaseWindow> _openWindow;

    public NodesWindow?        editor;
    public QueueWindow?        queue;
    public RunnerWindow?       runner;
    public DrawerWindow?       drawer;
    public BenchWindow?        bench;
    public PreviewWindow?      preview;
    public HistoryWindow?      history;
    public ConsoleWindow?      console;
    public PropertiesWindow?   properties;
    public GalleryWindow?      gallery;
    public ModelBrowserWindow? modelBrowser;
    public PreferencesWindow?  prefs;

    public AppWindowSet(Action<BaseWindow> openWindow)
    {
        _openWindow = openWindow;
    }

    /// <summary>
    /// Resolve a window handle by its string key. Used by layout restore
    /// and <see cref="OpenNamed"/> to go from a persisted name back to a
    /// live window reference.
    /// </summary>
    public BaseWindow? Named(string name) => name switch
    {
        "bench"   => bench,
        "preview" => preview,
        "history" => history,
        var _     => null
    };

    public bool OpenNamed(string name)
    {
        BaseWindow? wnd = Named(name);
        if (wnd is null) return false;
        _openWindow(wnd);
        return true;
    }

    public void ActivateEditorTab(
        string tabId,
        WorkflowGraph model,
        INodeRenderDelegate? @delegate,
        UndoStack? undo,
        EditorSessionState? restoreState) =>
        editor?.ActivateTab(tabId, model, @delegate, undo, restoreState);

    public void CloseEditorTab(string tabId) => editor?.CloseTab(tabId);

    public IReadOnlyDictionary<string, EditorSessionState> SnapshotEditorTabs()
    {
        if (editor is null) return new Dictionary<string, EditorSessionState>();
        return editor.CaptureTabStates();
    }

    public string? GetSelectedEditorNodeId()
    {
        NodeEditorWidget? widget = editor?.ActiveWidget;
        if (widget is null || widget.SelectedNodes.Count == 0) return null;
        return widget.SelectedNodes[0];
    }

    public string? ResolveGalleryDragPath(int dragId)
    {
        if (gallery is null) return null;
        GalleryEntry? entry = gallery.ResolveDrag(dragId);
        return entry?.Path;
    }

    public void SetExecutingNodes(HashSet<string> nodeIds)
    {
        NodeEditorWidget? widget                      = editor?.ActiveWidget;
        if (widget is not null) widget.ExecutingNodes = new HashSet<string>(nodeIds);
    }

    public void RefreshModelBrowser() => modelBrowser?.Refresh();
    public void RefreshModelBrowserIfStale() => modelBrowser?.RequestRefreshIfStale();
}
