using System.Text.Json;
using Vibekit.Core;
using Vibekit.Core;
using Vibekit.Core.Chrome;
using Vibekit.Core.Render;
using Vibekit.Platform.Layout;
using Vibekit.Platform.Preferences;
using Vibekit.Platform.Storage;
using Vibekit.Platform.Windows;
using Vibekit.Tracing;
using DockSide = Vibekit.Core.DockSide;

// Port of oomfi/app.py — `OmfiApp(AppEventHandlers, AppMenuMixin, AppKit)`.
//
// Python used multi-base mixin inheritance to spread the composition root
// across several `app_*.py` files while all methods ran with `self` bound to
// the same live app. C# has no multi-inheritance; the faithful 1:1 port is
// `partial class OomfiApp` spread across multiple files in this directory:
//
//     OomfiApp.cs                    — composition root (this file)
//     OomfiApp.EventHandlers.cs      — AppKit lifecycle hooks (on_setup/on_gui/…)
//     OomfiApp.Menu.cs               — [MenuCommand] decorated methods + tab strip
//     OomfiApp.Net.cs                — hosts the `_net` field wiring note, actual
//                                      surface is `AppNet.cs`
//     OomfiApp.Layouts.cs            — layout blueprint statics + migration
//     OomfiApp.WindowSet.cs          — hosts the `_windowSet` field wiring note,
//                                      actual surface is `AppWindowSet.cs`
//     OomfiApp.Workspace.cs          — hosts the `_workspace` field wiring note,
//                                      actual surface is `AppWorkspace.cs`
//     OomfiApp.DndHandlers.cs        — hosts the `_dnd` field wiring note, actual
//                                      surface is `AppDndHandlers.cs`
//
// Cross-worker note: this file names many types ported by sibling workers
// (ComfyClient, NodeRegistry, WorkflowGraph, NodesWindow, …). Those references
// are flagged with TODO[integration] where a method body needs the type but
// the type's exact C# shape is not yet locked in.
namespace Oomfi;

/// <summary>
/// Composition root — standalone ComfyUI frontend built directly on AppKit.
///
/// AppKit owns backend selection, frame lifecycle, dockspace shell, geometry
/// capture, notifications, and dev services so oomfi stays focused on
/// ComfyUI-specific business logic.
///
/// Wiring (from Python docstring):
///   OomfiApp creates and owns all subsystems:
///     - AppNet for server communication + lifecycle
///     - NodeRegistry + WorkflowGraph for the graph model
///     - NodesWindow, QueueWindow, PreviewWindow, etc.
///
///   Connection flow: Server menu → Connect() → fetch /object_info →
///   hydrate registry → create WorkflowGraph → wire into NodesWindow.
/// </summary>
public partial class OomfiApp : AppKit
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.app");

    // --- identity ----------------------------------------------------------
    // Mirrors Python class attributes: `title`, `app_id`, `description`,
    // `prefer_backend`. AppId overrides AppKit's virtual so the dev
    // supervisor derives the correct env-var key (OOMFI_DEV_CHILD).
    public const string Title = "oomfi";
    public override string AppId => "oomfi";
    public const string Description = "Native ComfyUI frontend";
    public const string PreferBackend = "sdl3";

    // --- construction inputs -----------------------------------------------
    private readonly string? _serverAddress;
    private readonly string? _loadPath;
    private readonly double? _lifeSeconds;
    private readonly string  _srcRoot;

    // --- state (initialized in OnSetup before first use) -------------------
    // Most of these are non-null once OnSetup runs; they are nullable only
    // to permit deferred construction inside OnSetup (Python does that in
    // __init__, but AppKit's OnLoad is the C# equivalent seam).
    private LocalStore? _store;
    // TODO[integration]: the real Notifier + KeybindManager types come from
    // Vibekit.Core. The Python code narrows them from `| None` because oomfi
    // always enables both via AppKitConfig defaults. Keep that narrowing here.
    // For now the AppKit base owns a KeybindManager via `Keybinds`.
    private Notifier? _notifier;

    // Primary font handle used by oomfi-specific widgets.
    private object? _font;
    private object? _fontBold;
    private object? _nodeFontSource;

    // Hot reload + devtools wiring — null when disabled at construction.
    private object? _hotReloader;
    private object? _devtoolsBridge;
    private object? _screenshot;
    private bool    _devUiEnabled;

    // ComfyUI subsystems — bound in OnSetup.
    private          NodeRegistry?                                  _registry;
    private          ComfyNodeRenderDelegate?                       _delegate;
    private readonly Dictionary<string, List<Action<ReloadResult>>> _reloadHandlers = [];

    // Live workspace authority + media custody actors (see partial files).
    private WorkflowOutputHistory? _outputHistory;
    private AppWorkspace?          _workspace;
    private TextureStore?          _textures;
    private NodeImageStore?        _nodeImages;
    private WorkflowSessionOps?    _fileOps;
    private AppDndHandlers?        _dnd;
    private AppNet?                _net;
    private ModelCatalog?          _modelCatalog;
    private object?                _executionChrome;  // OmfiExecutionChromeProvider

    private AppWindowSet? _windowset;

    // Keybind store — bridges defaults + user overrides for the prefs UI.
    private OmfiKeybindStore? _keybindStore;

    // Theme runtime.
    private OmfiTheme? _theme;
    private object?    _themeChrome;  // OmfiThemeChromeProvider

    // Layout blueprints (BUILTIN_LAYOUT_BLUEPRINTS populated in OnSetup).
    private IReadOnlyDictionary<string, LayoutBlueprint> _layoutBlueprints =
        new Dictionary<string, LayoutBlueprint>();

    /// <summary>
    /// Port of Python ``OmfiApp.__init__``. Python does heavy wiring at
    /// construction time; in C#/AppKit we stash inputs and defer wiring to
    /// <see cref="OnSetup"/>, which runs after the window + GL context exist.
    /// </summary>
    public OomfiApp(
        string? serverAddress = null,
        string? loadPath = null,
        double? lifeSeconds = null)
    {
        _serverAddress = serverAddress;
        _loadPath = loadPath;
        _lifeSeconds = lifeSeconds;
        // repo-root equivalent (three parents up from app.py). C# uses the
        // entry assembly directory by default; the Python value is used
        // for the file watcher which is dev-only.
        _srcRoot = AppContext.BaseDirectory;
        AppTitle = Title;
    }

    // ════════════════════════════════════════════════════════════════════
    // Preferences surface
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Typed registry of user-editable preferences, reached by section type.
    /// Python: ``OmfiApp.prefs``.
    /// </summary>
    public PrefsRegistry Prefs
    {
        get
        {
            if (_store is null)
                throw new InvalidOperationException(
                    "OomfiApp.Prefs accessed before OnSetup — AppKit has not launched yet.");
            return _store.Prefs;
        }
    }

    public LocalStore Store =>
        _store ?? throw new InvalidOperationException("OomfiApp.Store accessed before OnSetup.");

    public AppWindowSet WindowSet =>
        _windowset ?? throw new InvalidOperationException("OomfiApp.WindowSet accessed before OnSetup.");

    public AppWorkspace Workspace =>
        _workspace ?? throw new InvalidOperationException("OomfiApp.Workspace accessed before OnSetup.");

    public AppNet Net =>
        _net ?? throw new InvalidOperationException("OomfiApp.Net accessed before OnSetup.");

    public AppDndHandlers Dnd =>
        _dnd ?? throw new InvalidOperationException("OomfiApp.Dnd accessed before OnSetup.");

    public NodeRegistry Registry =>
        _registry ?? throw new InvalidOperationException("OomfiApp.Registry accessed before OnSetup.");

    public OmfiTheme Theme =>
        _theme ?? throw new InvalidOperationException("OomfiApp.Theme accessed before OnSetup.");

    public OmfiKeybindStore KeybindStore =>
        _keybindStore ?? throw new InvalidOperationException("OomfiApp.KeybindStore accessed before OnSetup.");

    public Notifier Notifier =>
        _notifier ?? throw new InvalidOperationException("OomfiApp.Notifier accessed before OnSetup.");

    /// <summary>
    /// Port of Python ``OmfiApp.workflow`` property. Active workflow;
    /// kept on the app as a stable shell-facing property.
    /// </summary>
    public WorkflowGraph? Workflow
    {
        get => _workspace?.Workflow;
        set
        {
            if (_workspace is not null) _workspace.Workflow = value;
        }
    }

    public string? ActiveWorkflowId => _workspace?.ActiveId;

    /// <summary>
    /// Route gallery drag payload to file_ops for workflow-from-PNG opening.
    /// Python: ``OmfiApp.on_gallery_drop``.
    /// </summary>
    public void OnGalleryDrop(int dragId)
    {
        if (_fileOps is null || _windowset is null) return;
        _fileOps.OpenGalleryDrop(dragId, _windowset.ResolveGalleryDragPath);
    }

    /// <summary>Reset pending dialog and drop modifier state on exit.</summary>
    private void ClearWorkflowFileState()
    {
        _fileOps?.ClearState();
        _dnd?.ClearState();
    }

    // ════════════════════════════════════════════════════════════════════
    // Application lifecycle — AppKit hooks
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Where Python's AppKit would call ``get_window_icon_path``. Points at
    /// the imported upstream ComfyUI square mark, materialized as a raster
    /// asset backends can apply at window-creation time.
    /// </summary>
    public string GetWindowIconPath() =>
        Path.Combine(_srcRoot, "gui", "assets", "comfy-window-icon.png");

    /// <summary>Python: ``OmfiApp.get_backend_create_options``.</summary>
    public Dictionary<string, object> GetBackendCreateOptions()
    {
        // TODO[integration]: base AppKit should expose a virtual
        // GetBackendCreateOptions(); once it does, call `base.…` and merge.
        return new Dictionary<string, object>
        {
            ["vsync"] = Prefs.Get<PerformancePrefs>().VsyncEnabled,
        };
    }

    public double? GetTargetFrameDuration()
    {
        var fps = Math.Max(1, Prefs.Get<PerformancePrefs>().TargetFps);
        return 1.0 / fps;
    }

    public bool RestoreToolWindowsOnLaunch =>
        Prefs.Get<StartupPrefs>().RestoreToolWindowsOnLaunch;

    // ════════════════════════════════════════════════════════════════════
    // Node-render delegate + hot-reload rebinding
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Port of Python ``_build_node_render_delegate``. Python pulls the class
    /// from ``import_module('oomfi.widgets.nodes.comfy_node_render_delegate')``
    /// each call so hot reload can swap the class without reloading oomfi.app.
    /// In C# without live module reload we construct the concrete type
    /// directly; the "live class pointer" seam is not expressible the same way.
    /// </summary>
    private ComfyNodeRenderDelegate BuildNodeRenderDelegate()
    {
        // TODO[integration]: ComfyNodeRenderDelegate.BindApp(this) — wired when
        //   Oomfi.Gui.ComfyNodeRenderDelegate lands.
        var d = new ComfyNodeRenderDelegate();
        d.BindApp(this);
        return d;
    }

    /// <summary>
    /// Swap in a fresh node-render delegate and rewire live editor surfaces.
    /// Port of Python ``_rebind_node_render_delegate``.
    /// </summary>
    private void RebindNodeRenderDelegate(string reason, string? modulePath = null)
    {
        var oldDelegate = _delegate;
        // Python: `release_prompt_shortcut_capture` opportunistically called.
        oldDelegate?.ReleasePromptShortcutCapture();
        var d = BuildNodeRenderDelegate();
        _delegate = d;
        _workspace?.BindDelegate(d);
        if (_windowset?.Editor is { } editor)
            editor.RebindDelegate(d);
        // Devtools register — skipped in C# port until a DevBridge lands.
        var tabs = _windowset?.Editor is { } ed && ed.Widgets is { } w ? w.Count : 0;
        _trace.TraceEvent(
            "workflow.delegate.rebound",
            $"reason={reason} module={modulePath ?? ""} editor_tabs={tabs}");
    }

    /// <summary>
    /// Register post-reload work for one module path. Python:
    /// ``on_module_reload``.
    /// </summary>
    public void OnModuleReload(string modulePath, Action<ReloadResult> handler)
    {
        if (!_reloadHandlers.TryGetValue(modulePath, out var list))
        {
            list = [];
            _reloadHandlers[modulePath] = list;
        }
        list.Add(handler);
    }

    private void DispatchModuleReload(ReloadResult result)
    {
        if (_reloadHandlers.TryGetValue(result.ModulePath, out var handlers))
        {
            foreach (var h in handlers) h(result);
        }
    }

    private void OnNodeRenderReload(ReloadResult result) =>
        RebindNodeRenderDelegate("hot_reload", result.ModulePath);

    /// <summary>
    /// Return the live Nodes window, repairing stale windowset handles.
    /// Port of Python ``_live_editor_window``.
    /// </summary>
    private NodesWindow? LiveEditorWindow()
    {
        var editor = _windowset?.Editor;
        if (editor is not null && Windows.Contains(editor)) return editor;
        foreach (var wnd in Windows)
        {
            if (wnd is NodesWindow nw && nw.WindowName == "Nodes")
            {
                if (_windowset is not null) _windowset.Editor = nw;
                return nw;
            }
        }
        return null;
    }

    private Dictionary<string, bool> BindEditorGizmos(NodesWindow editor)
    {
        if (_net is null || _outputHistory is null || _workspace is null)
            return new Dictionary<string, bool>();
        return new Dictionary<string, bool>
        {
            ["runner"] = editor.BindCanvasGizmo("runner", _net, editor),
            // BindCanvasGizmo takes params object[], so a bare method group
            // can't be passed — wrap in a Func<string?, string> to box it as
            // an object (CS8974). The gizmo resolver inspects by delegate type.
            ["queue"] = editor.BindCanvasGizmo(
                "queue", _net, _outputHistory, (Func<string?, string>)_workspace.GetLabel),
            ["node_tools"] = editor.BindCanvasGizmo("node_tools", editor),
        };
    }

    /// <summary>
    /// Repair live editor wiring after construction or hot reload. One
    /// operator owns the editor-side collaborator graph: delegate,
    /// gallery-drop callback, shared font source, and the floating gizmos.
    /// Port of Python ``_rewire_editor_window``.
    /// </summary>
    private void RewireEditorWindow(string reason, string? modulePath = null)
    {
        var prior = _windowset?.Editor;
        var editor = LiveEditorWindow();
        if (editor is null)
        {
            _trace.TraceEvent("editor.window.rewire",
                $"reason={reason} status=missing_editor");
            return;
        }
        var replacedHandle = !ReferenceEquals(prior, editor);
        editor.OnGalleryDrop = OnGalleryDrop;
        editor.FontSource = _nodeFontSource;
        if (_delegate is not null) editor.RebindDelegate(_delegate);
        var bound = BindEditorGizmos(editor);
        var routing = editor.GetCanvasChromeRouting();
        _trace.TraceEvent(
            "editor.window.rewire",
            $"reason={reason} module={modulePath ?? ""} replaced={replacedHandle} " +
            $"top_toolbar={routing.TopToolbarMode} queue_placement={routing.QueuePlacement} " +
            $"runner_bound={bound.GetValueOrDefault("runner")} " +
            $"queue_bound={bound.GetValueOrDefault("queue")} " +
            $"node_tools_bound={bound.GetValueOrDefault("node_tools")}");
    }

    private void OnEditorGizmoReload(ReloadResult result) =>
        RewireEditorWindow("hot_reload", result.ModulePath);

    /// <summary>
    /// Re-scan keybind actions with current overrides. Python:
    /// ``OmfiApp.reload_keybinds``.
    /// </summary>
    public void ReloadKeybinds()
    {
        // TODO[integration]: the KeybindManager C# surface doesn't expose
        // `chord_to_func` / `name_to_chords` dicts; those cleared-maps lines
        // need an equivalent .Reset() once Vibekit.Core.KeybindManager
        // grows it.
        var keyman = Keybinds;
        // keyman.Reset();
        // keyman.Scan(OmfiKeybindStore.GetEffectiveKeys(KeybindContext.Main, Prefs), this);
        // keyman.Scan(OmfiKeybindStore.GetEffectiveKeys(KeybindContext.AppKit, Prefs), this);
        // BindDefaultKeybinds(keyman);
        _trace.TraceEvent("keybinds.reload", "requested");
    }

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
        if (_workspace is null || _windowset is null || _net is null ||
            _outputHistory is null || _modelCatalog is null || _theme is null)
        {
            throw new InvalidOperationException(
                "CreateWindows called before subsystems were constructed.");
        }

        var editor = new NodesWindow(this);
        _windowset.Editor = editor;
        AddWindow(editor);
        RewireEditorWindow("startup");

        var queue = new QueueWindow(
            this,
            outputHistory: _outputHistory,
            workflowLabel: _workspace.GetLabel);
        queue.BindServer(_net);
        // QueueWindow.OnRevealPrompt is Action<string>; AppWorkspace.RevealPrompt
        // takes (string?, string? openWindow = null) and returns bool. Lambda
        // bridges the shape — the return value is only used by direct callers.
        queue.OnRevealPrompt = pid => _workspace.RevealPrompt(pid);
        _windowset.Queue = queue;
        AddWindow(queue);

        var runner = new RunnerWindow(this);
        runner.BindServer(_net);
        _windowset.Runner = runner;
        AddWindow(runner);

        _windowset.Drawer = new DrawerWindow(this);
        _windowset.Bench = new BenchWindow(this);
        _windowset.Preview = new PreviewWindow(this);
        _windowset.History = new HistoryWindow(this);
        _windowset.Console = new ConsoleWindow(this);
        _windowset.Properties = new PropertiesWindow(this);
        AddWindow(_windowset.Drawer);
        AddWindow(_windowset.Bench);
        AddWindow(_windowset.Preview);
        AddWindow(_windowset.History);
        AddWindow(_windowset.Console);
        AddWindow(_windowset.Properties);

        var gallery = new GalleryWindow(this);
        // Discard the bool success flag — GalleryWindow.OnLoadWorkflow
        // expects a (Path) -> void callback; error surfacing happens inside
        // OpenFromPng via the notifier.
        gallery.OnLoadWorkflow = p => _fileOps!.OpenFromPng(p);
        _windowset.Gallery = gallery;
        AddWindow(gallery);

        var modelBrowser = new ModelBrowserWindow(
            this,
            catalog: _modelCatalog,
            activeWorkflow: () => _workspace.Workflow,
            selectedNodeId: _windowset.GetSelectedEditorNodeId);
        _windowset.ModelBrowser = modelBrowser;
        AddWindow(modelBrowser);

        // TODO[integration]: PreferencesWindow class itself hasn't been ported
        // yet (δ1 owns Prefs/*, and the window body with it). Prefs.BuildPreferencesTabs
        // / ResetAllPreferences also arrive with that worker. Once it lands,
        // restore the constructor call here:
        //
        //   var prefs = new PreferencesWindow(
        //       this, tabs: Prefs.BuildPreferencesTabs(this),
        //       title: "Preferences", menuPath: "View/Preferences",
        //       defaultDockLocation: DockSide.Right, windowResizable: false,
        //       onReset: () => Prefs.ResetAllPreferences(this));
        //   _windowset.Prefs = prefs;
        //   AddWindow(prefs);

        foreach (var wnd in Windows)
        {
            // TODO[integration]: popup filter was `if (!wnd.IsPopup) wnd.Open()`
            // but Vibekit.Core.BaseWindow (which OmfiBaseWindow extends) has
            // no IsPopup — that field lives on Vibekit.Platform.Windows.BaseWindow.
            // No oomfi window currently registers as popup, so just flip IsOpen.
            wnd.IsOpen = true;
        }
        _trace.TraceEvent("app.windows.created", $"count={Windows.Count}");
    }

    private void AddWindow(IBaseWindow w) => OpenWindow(w);

    // ════════════════════════════════════════════════════════════════════
    // Clipboard — copy selected nodes (Ctrl+C bug-report scope)
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Copy selected nodes, or the whole workflow when nothing is selected.
    /// Reports should carry enough scene context to be useful as a bug
    /// report. ``Ctrl+C`` on an empty selection copies the whole workflow
    /// plus active canvas camera/selection state instead of failing with
    /// a notification dead-end.
    /// </summary>
    private void CopySelectedNodesToClipboard()
    {
        // TODO[integration]: depends on NodesWindow.ActiveWidget, WorkflowGraph
        // (Nodes/Edges/get_node_type), EditorSessionState.
        _trace.TraceEvent("workflow.copy_report", "stub");
    }

    /// <summary>
    /// Normalize clipboard-report payloads into stable JSON-friendly data.
    /// Node-info export is meant to be a truthful bug-report surface, not a
    /// "best effort until metadata grows teeth" convenience string.
    /// Port of Python ``_clipboard_jsonable``.
    /// </summary>
    private static object? ClipboardJsonable(object? value)
    {
        switch (value)
        {
            case null:
            case string:
            case int:
            case long:
            case float:
            case double:
            case bool:
                return value;
            case Enum e:
                return e.ToString();
            case IDictionary<string, object?> d:
                var m = new Dictionary<string, object?>(d.Count);
                foreach (var (k, v) in d) m[k] = ClipboardJsonable(v);
                return m;
            case System.Collections.IEnumerable seq:
                var list = new List<object?>();
                foreach (var item in seq) list.Add(ClipboardJsonable(item));
                return list;
            default:
                return value.ToString();
        }
    }

    private static string ClipboardJsonDumps(object? value) =>
        JsonSerializer.Serialize(ClipboardJsonable(value));

    // ════════════════════════════════════════════════════════════════════
    // Font loading
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Load NotoSans TTF fonts for panels and dynamic node-canvas text.
    /// imgui 1.92 can bake multiple sizes and rasterizer densities from one
    /// loaded font source. Oomfi therefore loads each source once, rebuilds
    /// the atlas once, and lets the node editor request zoom-matched baked
    /// variants at runtime instead of pre-building a manual ladder.
    /// </summary>
    public object? SetupFonts()
    {
        // TODO[integration]: InstallOomfiFonts once OmfiTheme ports its font
        // loader surface — was in Oomfi.Prefs.Theme before the Gui+Prefs
        // merge collapsed the namespace. Stubbed to null so bootstrap runs;
        // AppKit's font path kicks in until fonts are wired.
        _font = null;
        _fontBold = null;
        _nodeFontSource = null;
        return _nodeFontSource;
    }

    // ════════════════════════════════════════════════════════════════════
    // Dev tools — hot reload + devtools
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Capture the current framebuffer as PNG bytes for devtools.</summary>
    private byte[] TakeScreenshot()
    {
        // TODO[integration]: screenshot service belongs to the dev stack.
        return [];
    }

    /// <summary>
    /// Apply pending hot-reload changes. Triggered by keybind or menu.
    /// Returns True if any modules were reloaded.
    /// </summary>
    public bool ApplyGuiHotreload()
    {
        // TODO[integration]: ApplyReload lives on AppKit's dev subsystem.
        return false;
    }

    // ════════════════════════════════════════════════════════════════════
    // Cleanup
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Signal the main loop to exit after the current frame.</summary>
    [MenuCommand("File/Quit", Icon = "power-off")]
    public void Quit()
    {
        TraceMenuAction("file.quit");
        // TODO[integration]: AppKit.RequestQuit() — rename from Python's
        // `request_quit` when that lands on AppKit.
        _trace.TraceEvent("app.quit", "requested");
    }
}
