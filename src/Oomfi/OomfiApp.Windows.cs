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

public partial class OomfiApp
{
    public NodesWindow        editor;
    public QueueWindow        queue;
    public RunnerWindow       runner;
    public DrawerWindow       drawer;
    public BenchWindow        bench;
    public PreviewWindow      preview;
    public HistoryWindow      history;
    public ConsoleWindow      console;
    public PropertiesWindow   properties;
    public GalleryWindow      gallery;
    public ModelBrowserWindow modelBrowser;
    public PreferencesWindow  prefs;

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
    private void CreateWindows()
    {
        NodesWindow editor = new(this);
        AddWindow(editor);
        RewireEditorWindow("startup");

        queue = new QueueWindow(this, net);
        // QueueWindow.OnRevealPrompt is Action<string>; AppWorkspace.RevealPrompt
        // takes (string?, string? openWindow = null) and returns bool. Lambda
        // bridges the shape — the return value is only used by direct callers.
        queue.OnRevealPrompt = pid => workspace.RevealPrompt(pid);
        AddWindow(queue);

        RunnerWindow runner = new(this);
        runner.BindServer(net);
        AddWindow(runner);

        AddWindow(drawer     = new DrawerWindow(this));
        AddWindow(bench      = new BenchWindow(this));
        AddWindow(preview    = new PreviewWindow(this));
        AddWindow(history    = new HistoryWindow(this));
        AddWindow(console    = new ConsoleWindow(this));
        AddWindow(properties = new PropertiesWindow(this));

        AddWindow(gallery = new GalleryWindow(this)
        {
            // Discard the bool success flag — GalleryWindow.OnLoadWorkflow
            // expects a (Path) -> void callback; error surfacing happens inside
            // OpenFromPng via the notifier.
            OnLoadWorkflow = p => _fileOps!.OpenFromPng(p)
        });

        AddWindow(modelBrowser = new ModelBrowserWindow(this, net, () => workspace.Workflow, GetSelectedEditorNodeId));

        AddWindow(prefs = new PreferencesWindow(
            this,
            PreferenceTabs.Build(this),
            menuPath: "View/Preferences",
            defaultDockLocation: Vibekit.Platform.Layout.DockSide.Right,
            windowResizable: false,
            onReset: () => PreferenceTabs.ResetAll(this))
        );

        foreach (BaseWindow wnd in window)
        {
            if (wnd is { isPopup: true }) continue;
            wnd.open = true;
        }
        _log.TraceEvent("app.windows.created", $"count={window.Count}");
    }

    private void AddWindow(BaseWindow w) => OpenWindow(w);
}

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
// public class AppWindowSet
// {
// }
