using Vibekit.Platform.Layout;

// Window construction + long-lived window slots.
//
// Window handles live as plain typed fields directly on `OomfiApp`, and
// `CreateWindows` runs once during OnSetup to build/register them with AppKit's
// window manager so the base post-setup scan can menu/layout them.
//
// Construction stays on the app because the windows use app-scoped
// collaborators (server, workspace, prefs, theme, renderer, gallery-drag
// resolver).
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
    /// Build and wire the long-lived windows.
    /// </summary>
    private void CreateWindows()
    {
        editor = new NodesWindow(this);
        AddWindow(editor);
        EnsureEditorWindowConnected(editor, "startup");
        workspace.TabActivated += OnWorkspaceTabActivated;

        queue = new QueueWindow(this, net);
        // QueueWindow.OnRevealPrompt is Action<string>; AppWorkspace.RevealPrompt
        // takes (string?, string? openWindow = null) and returns bool. Lambda
        // bridges the shape — the return value is only used by direct callers.
        queue.OnRevealPrompt = pid => workspace.RevealPrompt(pid);
        AddWindow(queue);

        runner = new RunnerWindow(this);
        runner.SetServer(net);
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

        AddWindow(modelBrowser = new ModelBrowserWindow(this, net, () => Workflow, () => ActiveTab, GetSelectedEditorNode));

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
