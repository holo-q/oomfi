using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vibekit.Canvas;
using Vibekit.Core.Chrome;
using Vibekit.Core.Dev;
using Vibekit.Core.Render;
using Vibekit.Platform.Layout;
using Vibekit.Platform.Menus;
using Vibekit.Platform.Preferences;
using Vibekit.Platform.Render;
using Vibekit.Platform.Storage;
using Vibekit.Platform.Windows;
using Vibekit.Tracing;
using DockSide = Vibekit.Core.DockSide;
using KeybindManager = Vibekit.Platform.Keybinds.KeybindManager;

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
// Cross-worker note: this file names the app-layer collaborators that were
// ported by earlier waves (ComfyClient, NodeRegistry, WorkflowGraph,
// NodesWindow, …). Keep this partial as the composition root instead of
// moving ownership into individual windows.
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
public partial class OomfiApp : AppKit, IComfyRenderHost
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.app");

    // --- identity ----------------------------------------------------------
    // Mirrors Python class attributes: `title`, `app_id`, `description`,
    // `prefer_backend`. AppId overrides AppKit's virtual so the dev
    // supervisor derives the correct env-var key (OOMFI_DEV_CHILD).
    public const    string TITLE = "oomfi";
    public override string AppId => "oomfi";
    public const    string DESCRIPTION    = "Native ComfyUI frontend";
    public const    string PREFER_BACKEND = "sdl3";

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
    private Notifier?   _notifier;

    // Primary font handle used by oomfi-specific widgets.
    private INodeFont?       _font;
    private INodeFont?       _fontBold;
    private INodeFontSource? _nodeFontSource;

    // Hot reload + devtools wiring — null when disabled at construction.
    private DevServices?    _hotReloader;
    private DevtoolsBridge? _devtoolsBridge;
    private WinshotFbo?     _screenshot;
    private bool            _devUiEnabled;

    // AppKit integration actors. Python exposes these through connect_*
    // helpers; the C# AppKit shell is still minimal, so oomfi owns the
    // concrete managers and pumps the portions that already exist.
    private readonly KeybindManager           _menuKeybinds = new();
    private          MenuManager?             _menuManager;
    private          QuickPalette?            _quickPalette;
    private          LayoutManager?           _layoutManager;
    private readonly List<ChromeRailProvider> _chromeRailProviders = [];

    // ComfyUI subsystems — bound in OnSetup.
    private          NodeRegistry?                                  _registry;
    private          ComfyNodeRenderDelegate?                       _delegate;
    private readonly Dictionary<string, List<Action<ReloadResult>>> _reloadHandlers = [];

    // Live workspace authority + media custody actors (see partial files).
    private WorkflowOutputHistory?       _outputHistory;
    private AppWorkspace?                _workspace;
    private TextureStore?                _textures;
    private NodeImageStore?              _nodeImages;
    private WorkflowSessionOps?          _fileOps;
    private AppDndHandlers?              _dnd;
    private AppNet?                      _net;
    private ModelCatalog?                _modelCatalog;
    private OmfiExecutionChromeProvider? _executionChrome;

    private AppWindowSet? _windowset;

    // Keybind store — bridges defaults + user overrides for the prefs UI.
    private OmfiKeybindStore? _keybindStore;

    // Theme runtime.
    private OmfiTheme?               _theme;
    private OmfiThemeChromeProvider? _themeChrome;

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
        _loadPath      = loadPath;
        _lifeSeconds   = lifeSeconds;
        // repo-root equivalent (three parents up from app.py). C# uses the
        // entry assembly directory by default; the Python value is used
        // for the file watcher which is dev-only.
        _srcRoot = AppContext.BaseDirectory;
        AppTitle = TITLE;

        ConfigureTracing();
    }

    // Install oomfi's default trace presentation: silence the per-frame
    // render planes (they fire every frame at 0.00ms and drown out actual
    // interactions/state changes), and tint the `app.run` and `oomfi.*`
    // frames on the breadcrumb so the eye can pick the app scope out
    // across 100s of lines. VTR_TRACE_EXCLUDE env overrides still stack
    // on top via TracePolicy.FromEnv, which this call composes with.
    private static void ConfigureTracing()
    {
        TracePolicy.Configure(
            TracePolicy.FromEnv().WithExclude(
                // Frame-loop spans that fire every tick and don't carry
                // information a developer scanning the trace wants by
                // default. Warn/err inside them still surface (severity
                // override in AllowsRecord). Names mirror EditorSpanEvent
                // plus oomfi's per-frame drains; whitelist via
                // VTR_TRACE_PLANES when investigating a specific plane.
                "oomfi.frame",
                "oomfi.textures",
                "nodes.editor",
                "canvas",
                "frame",
                "gui",
                "pins",
                "nodes",
                "draw",
                "sync",
                "edges",
                "creation",
                "deletion",
                "menus",
                "shortcuts",
                "selection",
                "flow",
                "overlays",
                "palette",
                "undo_commit",
                "first_frame",
                "fonts.set_density"));

        // Breadcrumb palette — severity still overrides when warn/err hit.
        TraceColors.Register("app.run", TraceColors.Error);
        TraceColors.Register("oomfi", TraceColors.Highlight);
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

    public LocalStore       Store        => _store ?? throw new InvalidOperationException("OomfiApp.Store accessed before OnSetup.");
    public AppWindowSet     WindowSet    => _windowset ?? throw new InvalidOperationException("OomfiApp.WindowSet accessed before OnSetup.");
    public AppWorkspace     Workspace    => _workspace ?? throw new InvalidOperationException("OomfiApp.Workspace accessed before OnSetup.");
    public AppNet           Net          => _net ?? throw new InvalidOperationException("OomfiApp.Net accessed before OnSetup.");
    public AppDndHandlers   Dnd          => _dnd ?? throw new InvalidOperationException("OomfiApp.Dnd accessed before OnSetup.");
    public NodeRegistry     Registry     => _registry ?? throw new InvalidOperationException("OomfiApp.Registry accessed before OnSetup.");
    public OmfiTheme        Theme        => _theme ?? throw new InvalidOperationException("OomfiApp.Theme accessed before OnSetup.");
    public OmfiKeybindStore KeybindStore => _keybindStore ?? throw new InvalidOperationException("OomfiApp.KeybindStore accessed before OnSetup.");
    public Notifier         Notifier     => _notifier ?? throw new InvalidOperationException("OomfiApp.Notifier accessed before OnSetup.");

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

    public NodeEditorWidget? ActiveEditorWidget => _windowset?.editor?.ActiveWidget;

    public float ActiveCanvasZoom => ActiveEditorWidget?.Canvas.zoom ?? 1.0f;

    public NodeImageStore? NodeImages => _nodeImages;

    public void SyncPromptShortcutCapture() => ActiveEditorWidget?.Overlays._sync_shortcut_capture();

    public void ReleasePromptShortcutCapture() =>
        ActiveEditorWidget?.Overlays.ReleaseShortcutCapture();

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId) =>
        _nodeImages?.AssignGalleryEntry(nodeId, pinName, dragId);

    public void OpenNodeImagePicker(string nodeId, string pinName) =>
        _nodeImages?.OpenPicker(nodeId, pinName);

    public ComfyRenderImage? PreviewNodeImage(string imagePath, string folderType)
    {
        NodeImagePreview? preview = _nodeImages?.Preview(imagePath, folderType);
        return preview is null
            ? null
            : new ComfyRenderImage(
                preview,
                preview.Width,
                preview.Height,
                preview.ImagePath,
                (IntPtr)preview.TextureId);
    }

    public void RequestNodeImagePreview(string imagePath, string folderType) =>
        _nodeImages?.RequestPreview(imagePath, folderType);

    public ComfyRenderImage? LatestOutputForNode(string nodeId)
    {
        OutputEntry? entry = _outputHistory?.LatestOutputForNode(_workspace?.ActiveId, nodeId);
        return entry is null
            ? null
            : new ComfyRenderImage(
                entry,
                entry.Width,
                entry.Height,
                entry.Filename,
                (IntPtr)entry.TextureId);
    }

    public void RevealOutputEntry(ComfyRenderImage output, string target)
    {
        if (output.Source is OutputEntry entry)
            _workspace?.RevealOutputEntry(entry, target);
    }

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
        return new Dictionary<string, object>
        {
            ["vsync"] = Prefs.Get<PerformancePrefs>().VsyncEnabled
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
        ComfyNodeRenderDelegate d = new();
        d.BindApp(this);
        return d;
    }

    /// <summary>
    /// Swap in a fresh node-render delegate and rewire live editor surfaces.
    /// Port of Python ``_rebind_node_render_delegate``.
    /// </summary>
    private void RebindNodeRenderDelegate(string reason, string? modulePath = null)
    {
        ComfyNodeRenderDelegate? oldDelegate = _delegate;
        // Python: `release_prompt_shortcut_capture` opportunistically called.
        oldDelegate?.ReleasePromptShortcutCapture();
        ComfyNodeRenderDelegate d = BuildNodeRenderDelegate();
        _delegate = d;
        _workspace?.BindDelegate(d);
        if (_windowset?.editor is { } editor)
            editor.RebindDelegate(d);
        // Devtools register — skipped in C# port until a DevBridge lands.
        var tabs = _windowset?.editor is { } ed && ed.Widgets is { } w ? w.Count : 0;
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
        if (!_reloadHandlers.TryGetValue(modulePath, out List<Action<ReloadResult>>? list))
        {
            list                        = [];
            _reloadHandlers[modulePath] = list;
        }
        list.Add(handler);
    }

    private void DispatchModuleReload(ReloadResult result)
    {
        if (_reloadHandlers.TryGetValue(result.ModulePath, out List<Action<ReloadResult>>? handlers))
        {
            foreach (Action<ReloadResult> h in handlers) h(result);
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
        NodesWindow? editor = _windowset?.editor;
        if (editor is not null && Windows.Contains(editor)) return editor;
        foreach (BaseWindow wnd in Windows)
        {
            if (wnd is NodesWindow nw && nw.ImId == "Nodes")
            {
                if (_windowset is not null) _windowset.editor = nw;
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
            ["runner"] = editor.BindCanvasGizmo("runner", new GizmoBindArgs(_net, editor)),
            ["queue"] = editor.BindCanvasGizmo(
                "queue", new GizmoBindArgs(_net, _outputHistory, (Func<string?, string>)_workspace.GetLabel)),
            ["node_tools"] = editor.BindCanvasGizmo("node_tools", editor)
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
        NodesWindow? prior  = _windowset?.editor;
        NodesWindow? editor = LiveEditorWindow();
        if (editor is null)
        {
            _trace.TraceEvent("editor.window.rewire",
                $"reason={reason} status=missing_editor");
            return;
        }
        var replacedHandle = !ReferenceEquals(prior, editor);
        editor.OnGalleryDrop = OnGalleryDrop;
        editor.FontSource    = _nodeFontSource;
        if (_delegate is not null) editor.RebindDelegate(_delegate);
        Dictionary<string, bool> bound   = BindEditorGizmos(editor);
        CanvasChromeRouting      routing = editor.GetCanvasChromeRouting();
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
        if (Keybinds is { } coreKeybinds)
            coreKeybinds.ClearAll();

        // Core AppKit currently dispatches bare key names from Silk.NET.
        // Register the app-level non-modifier verbs directly and let the
        // richer menu keybind manager own decorator/menu shortcuts.
        Keybinds.Register("default", "f5", () => ApplyGuiHotreload());
        Keybinds.Register("default", "escape", Quit);

        _menuKeybinds.Clear();
        _menuKeybinds.AddProvider(this);
        _trace.TraceEvent("keybinds.reload", "core=f5,escape menu=shortcuts");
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

        NodesWindow editor = new(this);
        _windowset.editor = editor;
        AddWindow(editor);
        RewireEditorWindow("startup");

        QueueWindow queue = new(
            this,
            _outputHistory,
            _workspace.GetLabel);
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

        foreach (BaseWindow wnd in Windows)
        {
            if (wnd is { isPopup: true }) continue;
            wnd.open = true;
        }
        _trace.TraceEvent("app.windows.created", $"count={Windows.Count}");
    }

    private void AddWindow(BaseWindow w) => OpenWindow(w);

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
        NodesWindow?      editor   = _windowset?.editor;
        NodeEditorWidget? widget   = editor?.ActiveWidget;
        WorkflowGraph?    workflow = Workflow;
        if (widget is null || workflow is null) return;

        EditorSessionState            editorState                         = widget.SnapshotState();
        Dictionary<string, GraphNode> allNodes                            = new();
        foreach (GraphNode node in workflow.GetNodes()) allNodes[node.id] = node;
        List<GraphEdge> allEdges                                          = workflow.GetEdges();
        List<string>    selectedNodeIds                                   = widget.SelectedNodes;
        List<string>    nodeIds                                           = selectedNodeIds.Count > 0 ? selectedNodeIds : allNodes.Keys.ToList();
        var             copyScope                                         = selectedNodeIds.Count > 0 ? "selection" : "workflow";

        List<string> sections = new()
        {
            string.Join('\n', new[]
            {
                $"copy_scope: {copyScope}",
                $"node_count: {nodeIds.Count}",
                $"edge_count: {allEdges.Count}",
                $"canvas_pan: ({editorState.Pan.X:F1}, {editorState.Pan.Y:F1})",
                $"canvas_zoom: {editorState.Zoom:F3}",
                $"selected_nodes: {string.Join(",", editorState.SelectedNodes)}",
                $"selected_edges: {string.Join(",", editorState.SelectedEdges)}"
            })
        };

        List<string> copiedNodeIds = new();
        foreach (var nodeId in nodeIds)
        {
            if (!allNodes.TryGetValue(nodeId, out GraphNode? node)) continue;
            copiedNodeIds.Add(nodeId);

            NodeTypeDef? tdef  = workflow.GetNodeType(node.typeId);
            var          label = !string.IsNullOrEmpty(tdef?.Label) ? tdef.Label : node.typeId;
            List<string> lines = new()
            {
                $"=== {label} (#{nodeId}) ===",
                $"type: {node.typeId}",
                $"position: ({node.position.X:F0}, {node.position.Y:F0})"
            };
            if (node.size is { } size)
                lines.Add($"size: ({size.X:F0}, {size.Y:F0})");

            if (node.@params.Count > 0)
            {
                lines.Add("params:");
                foreach ((var key, NodeValue value) in node.@params)
                    lines.Add($"  {key}: {ClipboardJsonDumps(value)}");
            }

            List<string> incoming = new();
            List<string> outgoing = new();
            foreach (GraphEdge edge in allEdges)
            {
                if (edge.dstNode == nodeId)
                    incoming.Add($"  {edge.srcNode}.{edge.srcPin} -> {edge.dstPin}");
                if (edge.srcNode == nodeId)
                    outgoing.Add($"  {edge.srcPin} -> {edge.dstNode}.{edge.dstPin}");
            }
            if (incoming.Count > 0)
            {
                lines.Add("inputs:");
                lines.AddRange(incoming);
            }
            if (outgoing.Count > 0)
            {
                lines.Add("outputs:");
                lines.AddRange(outgoing);
            }

            if (tdef is not null)
            {
                List<string> inputSchema = new();
                foreach (PinDef pin in tdef.Inputs)
                {
                    var meta = pin.Metadata is { Count: > 0 }
                        ? $"  {ClipboardJsonDumps(pin.Metadata)}"
                        : "";
                    inputSchema.Add($"  {pin.Name}: {pin.TypeName}{meta}");
                }
                if (inputSchema.Count > 0)
                {
                    lines.Add("input_schema:");
                    lines.AddRange(inputSchema);
                }

                List<string> outputSchema = new();
                foreach (PinDef pin in tdef.Outputs)
                    outputSchema.Add($"  {pin.Name}: {pin.TypeName}");
                if (outputSchema.Count > 0)
                {
                    lines.Add("output_schema:");
                    lines.AddRange(outputSchema);
                }
            }
            sections.Add(string.Join('\n', lines));
        }

        ImGui.SetClipboardText(string.Join("\n\n", sections));
        _trace.TraceEvent(
            "workflow.copy_report",
            $"scope={copyScope} node_count={copiedNodeIds.Count} edge_count={allEdges.Count} " +
            $"canvas_pan=({editorState.Pan.X:F1},{editorState.Pan.Y:F1}) canvas_zoom={editorState.Zoom:F3}");
        Notifier.Push(
            copyScope == "selection"
                ? $"Copied {copiedNodeIds.Count} selected node{(copiedNodeIds.Count == 1 ? "" : "s")} to clipboard"
                : $"Copied workflow report ({copiedNodeIds.Count} node{(copiedNodeIds.Count == 1 ? "" : "s")}) to clipboard",
            2.0);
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
                Dictionary<string, object?> m      = new(d.Count);
                foreach ((var k, var v) in d) m[k] = ClipboardJsonable(v);
                return m;
            case System.Collections.IEnumerable seq:
                List<object?> list = new();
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
    public INodeFontSource? SetupFonts()
    {
        // The C# font installer is not a separate dependency yet; keep the
        // font-source lane explicit so NodesWindow can adopt it as soon as
        // the shared atlas loader lands.
        _font           = null;
        _fontBold       = null;
        _nodeFontSource = null;
        return _nodeFontSource;
    }

    // ════════════════════════════════════════════════════════════════════
    // Dev tools — hot reload + devtools
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Capture the current framebuffer as PNG bytes for devtools.</summary>
    private byte[] TakeScreenshot()
    {
        if (_screenshot is null) return [];
        try
        {
            return _screenshot.Render(() => { });
        }
        catch (Exception ex)
        {
            _trace.TraceEvent("app.screenshot.error", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Apply pending hot-reload changes. Triggered by keybind or menu.
    /// Returns True if any modules were reloaded.
    /// </summary>
    public bool ApplyGuiHotreload()
    {
        IReadOnlyList<ReloadResult> results = Dev?.ApplyReload() ?? [];
        return results.Count > 0;
    }

    // ════════════════════════════════════════════════════════════════════
    // Cleanup
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Signal the main loop to exit after the current frame.</summary>
    [MenuCommand("File/Quit", Icon = "power-off")]
    public void Quit()
    {
        TraceMenuAction("file.quit");
        _trace.TraceEvent("app.quit", "requested");
        RequestQuit();
    }

    private void RequestQuit()
    {
        FieldInfo? field  = typeof(AppKit).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic);
        var        window = field?.GetValue(this);
        window?.GetType().GetMethod("Close", Type.EmptyTypes)?.Invoke(window, []);
    }

    private sealed class OomfiLayoutStore : ILayoutStore
    {
        private readonly PrefsRegistry      _prefs;
        private readonly LayoutPresetsPrefs _presets;
        private readonly ActiveLayoutPrefs  _active;

        public OomfiLayoutStore(PrefsRegistry prefs)
        {
            _prefs       = prefs;
            _presets     = prefs.Get<LayoutPresetsPrefs>();
            _active      = prefs.Get<ActiveLayoutPrefs>();
            ActivePreset = _active.Value;
            Presets      = new List<Vibekit.Platform.Layout.LayoutPreset>();
            foreach (LayoutPreset p in _presets.Items)
            {
                Presets.Add(new Vibekit.Platform.Layout.LayoutPreset
                {
                    Name        = p.Name,
                    IniData     = p.IniData,
                    OpenWindows = new List<string>(p.OpenWindows),
                    WindowConfig = p.WindowConfig.ToDictionary(
                        kv => kv.Key,
                        kv => CloneJsonObject(kv.Value)),
                    IsBuiltin = p.IsBuiltin
                });
            }
        }

        public List<Vibekit.Platform.Layout.LayoutPreset> Presets      { get; }
        public string                                     ActivePreset { get; set; } = "";

        public void Write()
        {
            _presets.Items.Clear();
            foreach (Vibekit.Platform.Layout.LayoutPreset p in Presets)
            {
                _presets.Items.Add(new LayoutPreset(
                    p.Name,
                    p.IniData,
                    new List<string>(p.OpenWindows),
                    p.WindowConfig.ToDictionary(
                        kv => kv.Key,
                        kv => CloneJsonObject(kv.Value)),
                    p.IsBuiltin));
            }
            _prefs.Save(_presets);
            if (ActivePreset.Length > 0 && _active.Value != ActivePreset)
            {
                _prefs.Save(new ActiveLayoutPrefs { Value = ActivePreset });
            }
        }

        private static JsonObject CloneJsonObject(JsonObject obj) => (JsonObject)obj.DeepClone();
    }
}
