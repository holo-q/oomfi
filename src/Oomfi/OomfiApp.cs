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
// Python spread the composition root across `app_*.py` mixins. C# keeps the
// single app shell as partials grouped by responsibility:
//
//     OomfiApp.cs                — ctor/setup, prefs, keybinds, clipboard, quit
//     OomfiApp.Handlers.cs       — AppKit lifecycle hooks
//     OomfiApp.Menu.cs           — [MenuCommand] decorated methods + tab strip
//     OomfiApp.Layouts.cs        — layout blueprint statics + migration
//     OomfiApp.NodeRender.cs     — node renderer refresh + editor rewire
//     OomfiApp.Workspace.cs      — workspace/session helpers + active workflow
//     OomfiApp.Windows.cs        — typed window fields + CreateWindows
//     OomfiApp.Dnd.cs            — _dnd file-drop router
//     OomfiApp.Media.cs          — image artifacts + render host surface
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
///     - ComfyNet for server communication + lifecycle
///     - Comfy node catalog + WorkflowGraph for the graph model
///     - NodesWindow, QueueWindow, PreviewWindow, etc.
///
///   Connection flow: Server menu → Connect() → fetch /object_info →
///   hydrate registry → create WorkflowGraph → wire into NodesWindow.
/// </summary>
public partial class OomfiApp :
    AppKit,
    Vibekit.Platform.Keybinds.IKeybindProvider,
    Vibekit.Platform.Keybinds.IActionProvider,
    IMenuProvider
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.app");

    // --- identity ----------------------------------------------------------
    public override string Title => "oomfi";
    public override string AppID => "oomfi";

    // --- construction inputs -----------------------------------------------
    private readonly string? _serverAddress;
    private readonly string? _loadPath;

    // --- state (initialized in OnSetup before first use) -------------------
    // Initialized in OnSetup before any consumer; null! suppresses CS8618 for
    // fields the lifecycle guarantees but the analyzer cannot prove.
    public  ComfyNet                    net              = null!;
    // App-singleton history surface — owns per-surface state (last scope /
    // presentation by surface_id). Instantiated in OnSetup once workspace
    // exists; consumed by HistoryWindow and any other panel
    // that wants to render the workflow artifact timeline.
    public  HistoryUI                   historyUI        = null!;
    private OmfiExecutionChromeProvider _executionChrome = null!;
    private OmfiTheme?                  _theme;
    private OmfiKeybindStore?           _keybindStore;

    private Action? _startupLoad;
    private string  _activeId = "";
    private int     _counter;

    public LocalStore       Store        => store ?? throw new InvalidOperationException("OomfiApp.Store accessed before OnSetup.");
    public OmfiTheme        Theme        => _theme ?? throw new InvalidOperationException("OomfiApp.Theme accessed before OnSetup.");
    public OmfiKeybindStore KeybindStore => _keybindStore ?? throw new InvalidOperationException("OomfiApp.KeybindStore accessed before OnSetup.");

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
    public OomfiApp(string? serverAddress = null, string? loadPath = null)
    {
        _serverAddress = serverAddress;
        _loadPath      = loadPath;
        // _imageArtifacts lives on OomfiApp.Media.cs; the analyzer cannot prove
        // OnSetup runs before any consumer, so we suppress the CS8618 here.
        _imageArtifacts  = null!;
    }

    public new OomfiWorkspace workspace => (OomfiWorkspace)base.workspace;

    public WorkflowTab? ActiveTab => workspace.Active;

    public WorkflowId? ActiveWorkflow => WorkflowId.FromNullable(workspace.Active?.ID);

    /// <summary>
    /// Active workflow accessor — windows and overlays reach for `app.Workflow`
    /// to avoid threading the workspace through every callsite. The graph lives
    /// directly on Oomfi's concrete WorkflowTab; the base workspace stays generic.
    /// </summary>
    public WorkflowGraph? Workflow => workspace.Active?.graph;

    /// <summary>
    /// Resolve node schemas through the workflow-tab provider. Fallback
    /// definitions are tab session state; the graph only owns placed nodes.
    /// The active editor path remains first for the live workflow so window
    /// consumers see exactly what the renderer sees.
    /// </summary>
    public NodeDef? ResolveNodeDef(WorkflowGraph workflow, NodeTypeKey type)
    {
        NodeEditorWidget? widget = editor?.ActiveWidget;
        if (widget is not null && ReferenceEquals(widget.Model, workflow))
            return widget.ResolveNodeDef(type);
        WorkflowTab? tab = workspace.Tabs.FirstOrDefault(tab => ReferenceEquals(tab.graph, workflow));
        return tab?.GetNodeDef(type) ?? net.nodeCatalog.GetNodeDef(type);
    }

    protected override IWorkspace CreateWorkspace()
    {
        return new OomfiWorkspace(Prefs, notifier);
    }

    protected override void OnSetup()
    {
        _log.TraceEvent("app.lifecycle.setup.begin", "");

        if (_serverAddress is not null)
            Prefs.Get<ServerConfig>().Address = _serverAddress;

        _keybindStore = new OmfiKeybindStore(Prefs, this);

        // ── ComfyUI subsystems ─────────────────────────────────────────

        // Register oomfi-specific post-reload work. AppKit owns the
        // dispatcher; the handlers themselves stay here since they poke
        // at ComfyUI-specific actors (node renderer, editor gizmos).
        // Keys are Python dotted paths preserved from the original port so
        // a future oomfi-side reload bridge can publish the same events.
        OnModuleReload("oomfi.widgets.nodes.comfy_node_render_delegate", OnNodeRenderReload);
        foreach (string modulePath in new[]
                 {
                     "oomfi.windows.nodes.node_editor_window",
                     "oomfi.windows.nodes.runner_gizmo",
                     "oomfi.windows.nodes.queue_gizmo",
                     "oomfi.windows.nodes.node_tools_gizmo"
                 })
        {
            OnModuleReload(modulePath, OnEditorGizmoReload);
        }

        // ── Live workspace ───────────────────────────────────────────

        _imageArtifacts = new ImageArtifactStore(workspace, Textures);
        workspace.ArtifactRemoved  += _imageArtifacts.DiscardArtifact;
        workspace.PromptRemoved  += _imageArtifacts.DiscardPrompt;
        workspace.WorkflowClosed += _imageArtifacts.DiscardWorkflow;

        net = new ComfyNet(
            Prefs.Get<ServerConfig>().Address,
            workspace);
        net.LivePreviewReceived += _imageArtifacts.StageLivePreview;
        net.LivePreviewEnded    += _imageArtifacts.StageLivePreviewEnd;
        net.OutputImageLoaded   += _imageArtifacts.StageResultImage;
        net.HistoryPromptRemoved += _imageArtifacts.StagePromptRemoval;
        net.notifier = notifier;
        workspace.nodeCatalog = net.nodeCatalog;

        // History surface reads workflow-local output/run state through workspace.
        // Wired once at app boot; reused by every panel that renders history
        // (HistoryWindow today, BenchWindow strip in the future).
        historyUI = new HistoryUI(new HistorySurfaceContext(
            workspace,
            () => WorkflowId.FromNullable(workspace.ActiveID),
            _imageArtifacts.GetArtifactTexture));

        _executionChrome = new OmfiExecutionChromeProvider(net);

        _theme       = new OmfiTheme(Prefs, () => null);
        _themeChrome = new OmfiThemeChromeProvider(_theme);

        // Base auto-wires windows, menu providers, palette providers, and
        // layout after OnSetup returns; we only contribute data here.
        //  - `CreateWindows` adds BaseWindow instances to `window`
        //  - `menuManager` exists already; register the tab-strip bar widget
        //  - `chromeRailProviders` and `LayoutBlueprints` feed the post-setup scan
        CreateWindows();
        menu!.RegisterBarWidget(GUI_MenuTabs);
        _theme.Apply();
        chromeRailProviders.Add(_themeChrome);
        chromeRailProviders.Add(_executionChrome);

        ReloadKeybinds();

        net.StartListening();

        // TODO this should be a feature of AppKit
        // if (_lifeSeconds is { } life)
        // {
        //     _log.TraceEvent("app.life_timer.armed", $"seconds={life}");
        //     _ = Task.Run(async () =>
        //     {
        //         await Task.Delay(TimeSpan.FromSeconds(life));
        //         _log.TraceEvent("app.life_timer.expired", $"seconds={life}");
        //         Quit();
        //     });
        // }

        workspace.Bootstrap();

        if (Prefs.Get<ServerConfig>().AutoConnect)
        {
            net.Connect();
        }

        _log.TraceEvent(
            "app.lifecycle.setup.ready",
            $"tabs={workspace.Tabs.Count} active={workspace.ActiveID} " +
            $"connected={net.IsConnected}");
    }

    protected override void ConfigureTrace()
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
                "oomfi.workflow_images",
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
        TraceColors.Register("app.run", TraceColors.ERROR);
        TraceColors.Register("oomfi", TraceColors.HIGHLIGHT);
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
    public override void ReloadKeybinds()
    {
        base.ReloadKeybinds();
        keybinds.Register("default", "escape", Quit);
    }

    public void RegisterKeybinds(Vibekit.Platform.Keybinds.IKeybindBuilder builder) =>
        RegisterGeneratedKeybinds(builder);

    public void BuildMenu(MenuBuilder builder) =>
        BuildGeneratedMenu(builder);

    // Action-registry provider surface — hoisted from the former
    // reflection scan in OmfiKeybindStore.ScanMenuActionSpecs, which used
    // GetMethods(Public|Instance) + GetCustomAttribute<MenuCommandAttribute>
    // at boot to build the main-context ActionSpec table. The partial body
    // ships via Vibekit.Platform.Actions.Sourcegen.
    public void RegisterActions(Vibekit.Platform.Keybinds.IActionRegistry registry) =>
        RegisterGeneratedActions(registry);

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
        NodesWindow?      ed       = editor;
        NodeEditorWidget? widget   = ed?.ActiveWidget;
        WorkflowGraph?    workflow = Workflow;
        if (widget is null || workflow is null) return;

        EditorSessionState            editorState                         = widget.SnapshotState();
        Dictionary<string, GraphNode> allNodes                            = new();
        foreach (GraphNode node in workflow.GetNodes()) allNodes[node.id] = node;
        List<GraphEdge> allEdges                                          = workflow.GetEdges();
        List<string>    selectedNodeIds                                   = widget.SelectedNodes.Select(node => (string)node).ToList();
        List<string>    nodeIds                                           = selectedNodeIds.Count > 0 ? selectedNodeIds : allNodes.Keys.ToList();
        string          copyScope                                         = selectedNodeIds.Count > 0 ? "selection" : "workflow";

        List<string> sections =
        [
            string.Join('\n', new[]
            {
                $"copy_scope: {copyScope}",
                $"node_count: {nodeIds.Count}",
                $"edge_count: {allEdges.Count}",
                $"canvas_pan: ({editorState.pan.X:F1}, {editorState.pan.Y:F1})",
                $"canvas_zoom: {editorState.zoom:F3}",
                $"selected_nodes: {string.Join(",", editorState.selectedNodes)}",
                $"selected_edges: {string.Join(",", editorState.selectedEdges)}"
            })
        ];

        List<string> copiedNodeIds = [];
        foreach (string nodeId in nodeIds)
        {
            if (!allNodes.TryGetValue(nodeId, out GraphNode? node)) continue;
            copiedNodeIds.Add(nodeId);

            NodeDef? tdef  = ResolveNodeDef(workflow, node.typeId);
            string       label = !string.IsNullOrEmpty(tdef?.Label) ? tdef.Label : node.typeId;
            List<string> lines =
            [
                $"=== {label} (#{nodeId}) ===",
                $"type: {node.typeId}",
                $"position: ({node.position.X:F0}, {node.position.Y:F0})"
            ];
            if (node.size is { } size)
                lines.Add($"size: ({size.X:F0}, {size.Y:F0})");

            if (node.@params.Count > 0)
            {
                lines.Add("params:");
                foreach ((string key, NodeValue value) in node.@params)
                    lines.Add($"  {key}: {ClipboardJsonDumps(value)}");
            }

            List<string> incoming = [];
            List<string> outgoing = [];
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
                List<string> inputSchema = [];
                foreach (PinDef pin in tdef.Inputs)
                {
                    string meta = pin.Metadata is { Count: > 0 }
                        ? $"  {ClipboardJsonDumps(pin.Metadata)}"
                        : "";
                    inputSchema.Add($"  {pin.Name}: {pin.TypeName}{meta}");
                }
                if (inputSchema.Count > 0)
                {
                    lines.Add("input_schema:");
                    lines.AddRange(inputSchema);
                }

                List<string> outputSchema = [];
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

        ig.SetClipboardText(string.Join("\n\n", sections));
        _log.TraceEvent(
            "workflow.copy_report",
            $"scope={copyScope} node_count={copiedNodeIds.Count} edge_count={allEdges.Count} " +
            $"canvas_pan=({editorState.pan.X:F1},{editorState.pan.Y:F1}) canvas_zoom={editorState.zoom:F3}");
        notifier.Push(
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
    private byte[] TakeScreenshot()
    {
        if (screenshot is null) return [];
        try
        {
            return screenshot.Render(() => { });
        } catch (Exception ex)
        {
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
    public override void Quit()
    {
        TraceMenuAction("file.quit");
        _log.TraceEvent("app.quit", "requested");
        base.Quit();
    }
}
