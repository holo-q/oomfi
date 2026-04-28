// Window construction + long-lived window slots.
//
// Window handles live as plain typed fields directly on `OomfiApp`, and
// `CreateWindows` runs once during OnSetup to build/register them with AppKit's
// window manager so the base post-setup scan can menu/layout them.
//
// Construction stays on the app because the windows use app-scoped
// collaborators (server, workspace, prefs, theme, renderer, gallery-drag
// resolver).

using Oomfi.Prefs;
using Oomfi.Windows;
using Oomfi.Windows.Gallery;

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
    /// Build and wire the long-lived windows. Construction order matters
    /// where one window holds a direct reference to another (PropertiesWindow
    /// → ModelBrowserWindow, BenchWindow → HistoryWindow open action), so
    /// referenced windows are constructed before their consumers.
    /// </summary>
    private void CreateWindows()
    {
        editor = new NodesWindow(this, openProperties: () => OpenWindow(properties));
        AddWindow(editor);
        EnsureEditorWindowConnected(editor, "startup");
        workspace.TabActivated += OnWorkspaceTabActivated;

        // QueueWindow takes the reveal-prompt callback explicitly instead of
        // reaching back through the host app — one less concrete dependency
        // for the migration to BaseWindow + AppKit. RevealPrompt's bool
        // result is discarded; QueueWindow only fires-and-forgets.
        queue = new QueueWindow(this, net, promptId => RevealPrompt(promptId));
        AddWindow(queue);

        AddWindow(runner = new RunnerWindow(this, net));

        AddWindow(drawer = new DrawerWindow(
            this,
            activeWorkflow:   () => Workflow,
            activeWorkflowId: () => ActiveWorkflow,
            workflowName:     wid => workspace[wid]?.Name,
            resolveNodeDef:   ResolveNodeDef));

        // HistoryWindow takes the shared HistoryUi widget plus the
        // server-history delete callback directly. App.historyUi /
        // App.net.DeleteHistoryEntry hops are gone.
        AddWindow(history = new HistoryWindow(this, historyUi, net.DeleteHistoryEntry));

        AddWindow(bench = new BenchWindow(
            this,
            workspace:          workspace,
            activeWorkflow:     () => ActiveWorkflow,
            artifactTexture:    GetArtifactTexture,
            livePreviewTexture: GetLivePreviewTexture,
            openHistory:        () => OpenWindow(history)));

        AddWindow(preview = new PreviewWindow(
            this,
            workspace:          workspace,
            activeWorkflow:     () => ActiveWorkflow,
            artifactTexture:    GetArtifactTexture,
            livePreviewTexture: GetLivePreviewTexture));

        AddWindow(console = new ConsoleWindow(this));

        // ModelBrowserWindow must precede PropertiesWindow because Properties
        // takes a direct ModelBrowserWindow reference for its "Browse" button.
        AddWindow(modelBrowser = new ModelBrowserWindow(this, net, () => Workflow, () => ActiveTab, GetSelectedEditorNode));

        AddWindow(properties = new PropertiesWindow(
            this,
            activeEditorWidget: () => editor?.ActiveWidget,
            activeWorkflow:     () => Workflow,
            activeWorkflowId:   () => ActiveWorkflow,
            resolveNodeDef:     ResolveNodeDef,
            modelBrowser:       modelBrowser));

        AddWindow(gallery = new GalleryWindow(this)
        {
            // Discard the bool success flag — GalleryWindow.OnLoadWorkflow
            // expects a (Path) -> void callback; error surfacing happens inside
            // OpenFromPng via the notifier.
            OnLoadWorkflow = p => OpenFromPng(p)
        });

        AddWindow(prefs = new PreferencesWindow(
            this,
            PreferenceTabs.Build(this),
            menuPath: "View/Preferences",
            defaultDockLocation: Vibekit.Platform.Layout.DockSide.Right,
            windowResizable: false,
            onReset: () =>
            {
                PreferenceTabs.ResetAll(this);
                prefs.ReloadTabs(PreferenceTabs.Build(this));
            })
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
