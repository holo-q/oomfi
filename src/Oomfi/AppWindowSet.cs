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
    private readonly Action<IBaseWindow> _openWindow;

    public NodesWindow? Editor;
    public QueueWindow? Queue;
    public RunnerWindow? Runner;
    public DrawerWindow? Drawer;
    public BenchWindow? Bench;
    public PreviewWindow? Preview;
    public HistoryWindow? History;
    public ConsoleWindow? Console;
    public PropertiesWindow? Properties;
    public GalleryWindow? Gallery;
    public ModelBrowserWindow? ModelBrowser;
    public PreferencesWindow? Prefs;

    public AppWindowSet(Action<IBaseWindow> openWindow)
    {
        _openWindow = openWindow;
    }

    /// <summary>
    /// Resolve a window handle by its string key. Used by layout restore
    /// and <see cref="OpenNamed"/> to go from a persisted name back to a
    /// live window reference.
    /// </summary>
    public IBaseWindow? Named(string name) => name switch
    {
        "bench" => Bench,
        "preview" => Preview,
        "history" => History,
        _ => null,
    };

    public bool OpenNamed(string name)
    {
        var wnd = Named(name);
        if (wnd is null) return false;
        _openWindow(wnd);
        return true;
    }

    public void ActivateEditorTab(
        string tabId,
        WorkflowGraph model,
        INodeRenderDelegate? @delegate,
        UndoStack? undo,
        EditorSessionState? restoreState)
    {
        Editor?.ActivateTab(tabId, model, @delegate, undo, restoreState);
    }

    public void CloseEditorTab(string tabId) => Editor?.CloseTab(tabId);

    public IReadOnlyDictionary<string, EditorSessionState> SnapshotEditorTabs()
    {
        if (Editor is null) return new Dictionary<string, EditorSessionState>();
        return Editor.CaptureTabStates();
    }

    public string? GetSelectedEditorNodeId()
    {
        var widget = Editor?.ActiveWidget;
        if (widget is null || widget.SelectedNodes.Count == 0) return null;
        return widget.SelectedNodes[0];
    }

    public string? ResolveGalleryDragPath(int dragId)
    {
        if (Gallery is null) return null;
        var entry = Gallery.ResolveDrag(dragId);
        return entry?.Path;
    }

    public void SetExecutingNodes(HashSet<string> nodeIds)
    {
        var widget = Editor?.ActiveWidget;
        if (widget is not null) widget.ExecutingNodes = new HashSet<string>(nodeIds);
    }

    public void RefreshModelBrowser() => ModelBrowser?.Refresh();
    public void RefreshModelBrowserIfStale() => ModelBrowser?.RequestRefreshIfStale();
}
