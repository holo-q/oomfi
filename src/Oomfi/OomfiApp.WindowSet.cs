using Vibekit.Platform.Layout;

// Window-set actor + window construction.
//
// AppWindowSet owns the app's long-lived window handles plus the small public
// API other actors reach for at runtime (editor tab activation, executing-node
// set, model browser refresh, gallery-drag path resolution). The live instance
// is constructed in OnSetup; CreateWindows runs once after that to build and
// wire every window, then OpenWindow (via AddWindow) registers them with
// AppKit's window manager so the base's post-setup scan can menu/layout them.
//
// Construction stays on the app because the windows bind to app-scoped
// collaborators (server, workspace, prefs, theme, renderer, gallery-drag
// resolver). Moving the whole composition into AppWindowSet would have forced
// that collaborator graph through the constructor and defeated the point of
// the partial — the app shell already owns those actors, so the carve-out
// keeps the full window build block here alongside its backing field.
namespace Oomfi;

public partial class OomfiApp {
    private AppWindowSet _windowset;

    public AppWindowSet WindowSet =>
        _windowset ?? throw new InvalidOperationException("OomfiApp.WindowSet accessed before OnSetup.");

    // ════════════════════════════════════════════════════════════════════
    // Window creation — port of ``OmfiApp._create_windows``
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Build and wire the long-lived window set.
    ///
    /// ``AppWindowSet`` owns durable window handles plus the small runtime
    /// query/update surface other actors need. Construction stays here
    /// because the app shell already owns the server, workspace, prefs,
    /// delegate, and workflow ingress actors that windows bind to.
    /// </summary>
    private void CreateWindows() {
        if (_workspace is null || _windowset is null || _net is null ||
            _outputHistory is null || _modelCatalog is null || _theme is null) {
            throw new InvalidOperationException(
                "CreateWindows called before subsystems were constructed.");
        }

        NodesWindow editor = new(this);
        _windowset.editor = editor;
        AddWindow(editor);
        RewireEditorWindow("startup");

        QueueWindow queue = new(this, _outputHistory, _workspace.GetLabel);
        queue.BindServer(_net);
        // QueueWindow.OnRevealPrompt is Action<string>; AppWorkspace.RevealPrompt
        // takes (string?, string? openWindow = null) and returns bool. Lambda
        // bridges the shape — the return value is only used by direct callers.
        queue.OnRevealPrompt = pid => _workspace.RevealPrompt(pid);
        _windowset.queue     = queue;
        AddWindow(queue);

        RunnerWindow runner = new(this);
        runner.BindServer(_net);
        _windowset.runner = runner;
        AddWindow(runner);

        _windowset.drawer     = new DrawerWindow(this);
        _windowset.bench      = new BenchWindow(this);
        _windowset.preview    = new PreviewWindow(this);
        _windowset.history    = new HistoryWindow(this);
        _windowset.console    = new ConsoleWindow(this);
        _windowset.properties = new PropertiesWindow(this);
        AddWindow(_windowset.drawer);
        AddWindow(_windowset.bench);
        AddWindow(_windowset.preview);
        AddWindow(_windowset.history);
        AddWindow(_windowset.console);
        AddWindow(_windowset.properties);

        GalleryWindow gallery = new(this);
        // Discard the bool success flag — GalleryWindow.OnLoadWorkflow
        // expects a (Path) -> void callback; error surfacing happens inside
        // OpenFromPng via the notifier.
        gallery.OnLoadWorkflow = p => _fileOps!.OpenFromPng(p);
        _windowset.gallery     = gallery;
        AddWindow(gallery);

        ModelBrowserWindow modelBrowser = new(
            this,
            _modelCatalog,
            () => _workspace.Workflow,
            _windowset.GetSelectedEditorNodeId);
        _windowset.modelBrowser = modelBrowser;
        AddWindow(modelBrowser);

        PreferencesWindow prefs = new(
            this,
            PreferenceTabs.Build(this),
            "Preferences",
            menuPath: "View/Preferences",
            defaultDockLocation: Vibekit.Platform.Layout.DockSide.Right,
            windowResizable: false,
            onReset: () => PreferenceTabs.ResetAll(this));
        _windowset.prefs = prefs;
        AddWindow(prefs);

        foreach (BaseWindow wnd in window) {
            if (wnd is { isPopup: true }) continue;
            wnd.open = true;
        }
        _log.TraceEvent("app.windows.created", $"count={window.Count}");
    }

    private void AddWindow(BaseWindow w) => OpenWindow(w);
}
