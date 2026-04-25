using Vibekit.Platform.Layout;

// Window construction + long-lived window slots.
//
// The former AppWindowSet wrapper has been collapsed into the app shell —
// window handles live as plain typed fields directly on `OomfiApp`, and
// `CreateWindows` runs once during OnSetup to build/register them with
// AppKit's window manager so the base's post-setup scan can menu/layout them.
//
// Construction stays on the app because the windows bind to app-scoped
// collaborators (server, workspace, prefs, theme, renderer, gallery-drag
// resolver). Routing those through a dedicated WindowSet wrapper added a
// hop without isolating any of the wiring, so the wrapper is gone.
namespace Oomfi;

public partial class OomfiApp
{
    // Window slots — initialized in CreateWindows during OnSetup. null!
    // suppresses CS8618 because the lifecycle, not the analyzer, guarantees
    // these are populated before any consumer reaches them.
    public NodesWindow        editor       = null!;
    public QueueWindow        queue        = null!;
    public RunnerWindow       runner       = null!;
    public DrawerWindow       drawer       = null!;
    public BenchWindow        bench        = null!;
    public PreviewWindow      preview      = null!;
    public HistoryWindow      history      = null!;
    public ConsoleWindow      console      = null!;
    public PropertiesWindow   properties   = null!;
    public GalleryWindow      gallery      = null!;
    public ModelBrowserWindow modelBrowser = null!;
    public PreferencesWindow  prefs        = null!;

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
        editor = new NodesWindow(this);
        AddWindow(editor);
        RewireEditorWindow("startup");

        queue = new QueueWindow(this, net);
        // QueueWindow.OnRevealPrompt is Action<string>; AppWorkspace.RevealPrompt
        // takes (string?, string? openWindow = null) and returns bool. Lambda
        // bridges the shape — the return value is only used by direct callers.
        queue.OnRevealPrompt = pid => workspace.RevealPrompt(pid);
        AddWindow(queue);

        runner = new RunnerWindow(this);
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
            OnLoadWorkflow = p => OpenFromPng(p)
        });

        AddWindow(modelBrowser = new ModelBrowserWindow(this, net, () => Workflow, GetSelectedEditorNodeId));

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
