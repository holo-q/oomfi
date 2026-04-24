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
//     OomfiApp.cs                — composition root (this file): ctor, identity,
//                                  trace presentation, Prefs, shell keybinds,
//                                  CreateWindows, clipboard, Quit, and the
//                                  fields that glue everything else together
//                                  (_windowset, _dnd, _theme, _keybindStore)
//     OomfiApp.EventHandlers.cs  — AppKit lifecycle hooks (OnSetup, OnGui, …)
//     OomfiApp.Menu.cs           — [MenuCommand] decorated methods + tab strip
//     OomfiApp.Layouts.cs        — layout blueprint statics + migration
//     OomfiApp.NodeRender.cs     — _nodeRegistry, _nodeRenderer + delegate
//                                  rebind + editor rewire (hot reload)
//     OomfiApp.Workspace.cs      — _workspace, _outputHistory, _fileOps +
//                                  shell-facing Workflow / ActiveWorkflowId
//     OomfiApp.Net.cs            — _net, _modelCatalog, _executionChrome
//     OomfiApp.Media.cs          — _textures, _nodeImages + the IComfyRenderHost
//                                  image surface (delegates into the two actors)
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
public partial class OomfiApp :
    AppKit,
    IComfyRenderHost,
    Vibekit.Platform.Keybinds.IKeybindProvider,
    IMenuProvider {
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.app");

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
    //
    // Actor fields are split into dedicated partial files (see
    // OomfiApp.NodeRender.cs, .Workspace.cs, .Net.cs, .Media.cs). What's
    // left on the composition root is the DnD router, theme, keybind store,
    // and the window-set registry — the collaborators that glue everything
    // else together. The public accessor properties for those fields live
    // here next to the fields.
    private AppDndHandlers    _dnd;
    private AppWindowSet      _windowset;
    private OmfiTheme?        _theme;
    private OmfiKeybindStore? _keybindStore;

    public LocalStore       Store        => store ?? throw new InvalidOperationException("OomfiApp.Store accessed before OnSetup.");
    public AppWindowSet     WindowSet    => _windowset ?? throw new InvalidOperationException("OomfiApp.WindowSet accessed before OnSetup.");
    public AppDndHandlers   Dnd          => _dnd ?? throw new InvalidOperationException("OomfiApp.Dnd accessed before OnSetup.");
    public OmfiTheme        Theme        => _theme ?? throw new InvalidOperationException("OomfiApp.Theme accessed before OnSetup.");
    public OmfiKeybindStore KeybindStore => _keybindStore ?? throw new InvalidOperationException("OomfiApp.KeybindStore accessed before OnSetup.");
    public Notifier         Notifier     => notifier ?? throw new InvalidOperationException("OomfiApp.Notifier accessed before OnSetup.");

    private OmfiThemeChromeProvider? _themeChrome;

    /// <summary>
    /// Tell AppKit which layout presets to seed the <see cref="LayoutManager"/>
    /// with. The built-in table is static; the override lets AppKit's setup
    /// cycle pick it up without an explicit wiring call from OnSetup.
    /// </summary>
    protected override IReadOnlyDictionary<string, LayoutBlueprint> LayoutBlueprints =>
        BuiltinLayoutBlueprints;

    /// <summary>
    /// Port of Python ``OmfiApp.__init__``. Python does heavy wiring at
    /// construction time; in C#/AppKit we stash inputs and defer wiring to
    /// <see cref="OnSetup"/>, which runs after the window + GL context exist.
    /// </summary>
    public OomfiApp(
        string? serverAddress = null,
        string? loadPath = null,
        double? lifeSeconds = null) {
        _serverAddress = serverAddress;
        _loadPath      = loadPath;
        _lifeSeconds   = lifeSeconds;
        // repo-root equivalent (three parents up from app.py). C# uses the
        // entry assembly directory by default; the Python value is used
        // for the file watcher which is dev-only.
        _srcRoot = AppContext.BaseDirectory;
        Title    = TITLE;
    }

    // Install oomfi's default trace presentation: silence the per-frame
    // render planes (they fire every frame at 0.00ms and drown out actual
    // interactions/state changes), and tint the `app.run` and `oomfi.*`
    // frames on the breadcrumb so the eye can pick the app scope out
    // across 100s of lines. VTR_TRACE_EXCLUDE env overrides still stack
    // on top via TracePolicy.FromEnv, which this call composes with.
    protected override void ConfigureTrace() {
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
    public PrefsRegistry Prefs {
        get {
            if (store is null)
                throw new InvalidOperationException(
                    "OomfiApp.Prefs accessed before OnSetup — AppKit has not launched yet.");
            return store.Prefs;
        }
    }


    /// <summary>
    /// Re-scan keybind actions with current overrides. Stacks an app-level
    /// traced <c>escape</c> → <see cref="Quit"/> on top of the AppKit base
    /// (F5 hot-reload + menu-keybind re-scan). Python: ``OmfiApp.reload_keybinds``.
    /// </summary>
    public override void ReloadKeybinds() {
        base.ReloadKeybinds();
        keybinds.Register("default", "escape", Quit);
    }

    public void RegisterKeybinds(Vibekit.Platform.Keybinds.IKeybindBuilder builder) =>
        RegisterGeneratedKeybinds(builder);

    public void BuildMenu(MenuBuilder builder) =>
        BuildGeneratedMenu(builder);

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
    private void CopySelectedNodesToClipboard() {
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
        string          copyScope                                         = selectedNodeIds.Count > 0 ? "selection" : "workflow";

        List<string> sections = [
            string.Join('\n', new[] {
                $"copy_scope: {copyScope}",
                $"node_count: {nodeIds.Count}",
                $"edge_count: {allEdges.Count}",
                $"canvas_pan: ({editorState.Pan.X:F1}, {editorState.Pan.Y:F1})",
                $"canvas_zoom: {editorState.Zoom:F3}",
                $"selected_nodes: {string.Join(",", editorState.SelectedNodes)}",
                $"selected_edges: {string.Join(",", editorState.SelectedEdges)}"
            })
        ];

        List<string> copiedNodeIds = [];
        foreach (string nodeId in nodeIds) {
            if (!allNodes.TryGetValue(nodeId, out GraphNode? node)) continue;
            copiedNodeIds.Add(nodeId);

            NodeTypeDef? tdef  = workflow.GetNodeType(node.typeId);
            string       label = !string.IsNullOrEmpty(tdef?.Label) ? tdef.Label : node.typeId;
            List<string> lines = [
                $"=== {label} (#{nodeId}) ===",
                $"type: {node.typeId}",
                $"position: ({node.position.X:F0}, {node.position.Y:F0})"
            ];
            if (node.size is { } size)
                lines.Add($"size: ({size.X:F0}, {size.Y:F0})");

            if (node.@params.Count > 0) {
                lines.Add("params:");
                foreach ((string key, NodeValue value) in node.@params)
                    lines.Add($"  {key}: {ClipboardJsonDumps(value)}");
            }

            List<string> incoming = [];
            List<string> outgoing = [];
            foreach (GraphEdge edge in allEdges) {
                if (edge.dstNode == nodeId)
                    incoming.Add($"  {edge.srcNode}.{edge.srcPin} -> {edge.dstPin}");
                if (edge.srcNode == nodeId)
                    outgoing.Add($"  {edge.srcPin} -> {edge.dstNode}.{edge.dstPin}");
            }
            if (incoming.Count > 0) {
                lines.Add("inputs:");
                lines.AddRange(incoming);
            }
            if (outgoing.Count > 0) {
                lines.Add("outputs:");
                lines.AddRange(outgoing);
            }

            if (tdef is not null) {
                List<string> inputSchema = [];
                foreach (PinDef pin in tdef.Inputs) {
                    string meta = pin.Metadata is { Count: > 0 }
                        ? $"  {ClipboardJsonDumps(pin.Metadata)}"
                        : "";
                    inputSchema.Add($"  {pin.Name}: {pin.TypeName}{meta}");
                }
                if (inputSchema.Count > 0) {
                    lines.Add("input_schema:");
                    lines.AddRange(inputSchema);
                }

                List<string> outputSchema = [];
                foreach (PinDef pin in tdef.Outputs)
                    outputSchema.Add($"  {pin.Name}: {pin.TypeName}");
                if (outputSchema.Count > 0) {
                    lines.Add("output_schema:");
                    lines.AddRange(outputSchema);
                }
            }
            sections.Add(string.Join('\n', lines));
        }

        ig.SetClipboardText(string.Join("\n\n", sections));
        _log.TraceEvent(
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
    private static object? ClipboardJsonable(object? value) {
        switch (value) {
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
                Dictionary<string, object?> m             = new(d.Count);
                foreach ((string k, object? v) in d) m[k] = ClipboardJsonable(v);
                return m;
            case System.Collections.IEnumerable seq:
                List<object?> list = [];
                foreach (object? item in seq) list.Add(ClipboardJsonable(item));
                return list;
            default:
                return value.ToString();
        }
    }

    private static string ClipboardJsonDumps(object? value) =>
        JsonSerializer.Serialize(ClipboardJsonable(value));

    // ════════════════════════════════════════════════════════════════════
    // Dev tools — hot reload + devtools
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Capture the current framebuffer as PNG bytes for devtools.</summary>
    private byte[] TakeScreenshot() {
        if (screenshot is null) return [];
        try {
            return screenshot.Render(() => { });
        } catch (Exception ex) {
            _log.TraceEvent("app.screenshot.error", ex.Message);
            return [];
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Cleanup
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Traced + menu-decorated quit. Base does the actual window close;
    /// oomfi adds the trace event and File menu surface.
    /// </summary>
    [MenuCommand("File/Quit", Icon = "power-off")]
    public override void Quit() {
        TraceMenuAction("file.quit");
        _log.TraceEvent("app.quit", "requested");
        base.Quit();
    }
}
