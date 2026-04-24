using Vibekit.Platform.Layout;
using Vibekit.Tracing;

// Port of oomfi/app_event_handlers.py — AppKit lifecycle hooks and devhost
// wiring. The app shell should expose framework entrypoints and durable
// actors, not a bag of inline lifecycle code. Workspace/server/media/window
// choreography now lives on their real owners; this partial keeps only the
// AppKit hook surface plus devhost wiring.
namespace Oomfi;

public partial class OomfiApp
{
    // Frame-trace thresholds — port of _FRAME_APP_TRACE_THRESHOLDS.
    private static readonly Dictionary<string, double> _frameAppTraceThresholds = new()
    {
        ["render.frame.app"]         = 4.0,
        ["render.frame.app.dialogs"] = 2.0
    };

    /// <summary>
    /// Periodic session checkpoint for crash-tolerant devhost relaunch.
    /// Captures workspace session and flushes the typed prefs section
    /// when it changed. Port of Python ``on_persist_state``.
    /// </summary>
    public override bool OnPersistState()
    {
        if (_workspace is null) return false;
        bool changed = _workspace.Session.Capture();
        if (changed && store is not null)
            store.Flush(Prefs.Get<WorkflowSessionPrefs>());
        return changed;
    }

    /// <summary>
    /// Apply oomfi-specific prefs schema migrations. AppKit calls this once
    /// after opening the LocalStore and before any consumer reads, so the
    /// upgraded sections are visible throughout <see cref="OnSetup"/>.
    /// </summary>
    protected override void OnPrefsMigrate(LocalStore store)
    {
        MigrateLayoutPrefs(
            store.Prefs.Get<LayoutPresetsPrefs>(),
            store.Prefs.Get<ActiveLayoutPrefs>());
    }

    /// <summary>
    /// Port of Python ``on_setup``. AppKit hook — runs once after window +
    /// GL context exist, and after the base has constructed the LocalStore,
    /// notifier, and dev actors. Wires up windows, keybinds, menus, palette,
    /// theme, chrome rails, layout, server binding, and bootstrap.
    /// </summary>
    protected override void OnSetup()
    {
        _log.TraceEvent("app.lifecycle.setup.begin", "");

        // CLI --server override lands after AppKit's prefs migrations have
        // run (see OnPrefsMigrate) and before any consumer reads the typed
        // ServerConfig section below.
        if (_serverAddress is not null)
            Prefs.Get<ServerConfig>().Address = _serverAddress;

        _keybindStore = new OmfiKeybindStore(Prefs);
        _windowset    = new AppWindowSet(w => OpenWindow(w));

        // ── ComfyUI subsystems ─────────────────────────────────────────
        _nodeRegistry = new NodeRegistry();
        _nodeRenderer = BuildNodeRenderDelegate();

        // Register oomfi-specific post-reload work. AppKit owns the
        // dispatcher; the handlers themselves stay here since they poke
        // at ComfyUI-specific actors (render delegate, editor gizmos).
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
        // The app revolves around one live workspace authority. Session
        // persistence hangs off `workspace.Session` instead of being welded
        // into the live tab/workflow actor.
        _workspace = new AppWorkspace(
            _nodeRegistry,
            _outputHistory,
            Prefs,
            _windowset,
            notifier,
            _nodeRenderer);

        // Media custody actors — constructed directly instead of behind a
        // wrapper surface. OmfiMedia was pure delegation with zero behavior;
        // the Actor Law says "wrapper surfaces are not ownership."
        _textures = new TextureStore(
            _outputHistory,
            () => _workspace.ActiveId);
        // NodeImageStore lives on the render delegate — the app still
        // constructs because the store's deps (workspace, registry, gallery
        // drag resolver) are app-scoped, but ownership moves to the
        // renderer via BindImages below. _dnd and _net still receive the
        // same instance for their own image-side integration.
        NodeImageStore nodeImages = new(
            notifier,
            _nodeRegistry,
            _workspace,
            () => _workspace.ActiveId,
            () => _workspace.Active,
            _windowset.GetSelectedEditorNodeId,
            _windowset.ResolveGalleryDragPath,
            null);
        _nodeRenderer.BindImages(nodeImages);
        // Workflow file I/O actor — dialog ingress, save/open, startup load.
        _fileOps = new WorkflowSessionOps(
            _workspace,
            _nodeRegistry,
            notifier,
            _loadPath);

        // Drop router — owns modifier capture and per-path classification
        // policy. Collaborators injected so it never reaches through the shell.
        _dnd = new AppDndHandlers(
            _fileOps,
            nodeImages,
            notifier,
            () => Prefs.Get<EditorPrefs>(),
            _nodeRegistry);

        _net = new AppNet(
            Prefs.Get<ServerConfig>().Address,
            _nodeRegistry,
            _workspace,
            _windowset,
            _textures,
            nodeImages,
            _outputHistory,
            notifier);
        _modelCatalog = new ModelCatalog(
            _net.Client,
            notifier);
        nodeImages.BindServer(_net);
        _workspace.BindStartupLoad(_fileOps.AutoLoadStartupFile);
        _executionChrome = new OmfiExecutionChromeProvider(_net.ExecutionView);

        _theme       = new OmfiTheme(Prefs, () => null);
        _themeChrome = new OmfiThemeChromeProvider(_theme);

        // Base auto-wires windows, menu providers, palette providers, and
        // layout after OnSetup returns; we only contribute data here.
        //  - `CreateWindows` adds BaseWindow instances to `window`
        //  - `menuManager` exists already; register the tab-strip bar widget
        //  - `chromeRailProviders` and `LayoutBlueprints` feed the post-setup scan
        CreateWindows();
        menuManager!.RegisterBarWidget(GuiMenuTabs);
        _theme.Apply();
        chromeRailProviders.Add(_themeChrome);
        chromeRailProviders.Add(_executionChrome);

        ReloadKeybinds();

        _net.Bind();
        if (_windowset.console is not null) _net.BindConsole(_windowset.console);

        if (_lifeSeconds is { } life)
        {
            _log.TraceEvent("app.life_timer.armed", $"seconds={life}");
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(life));
                _log.TraceEvent("app.life_timer.expired", $"seconds={life}");
                Quit();
            });
        }

        _workspace.Bootstrap();

        if (Prefs.Get<ServerConfig>().AutoConnect)
        {
            _net.Connect();
        }

        _log.TraceEvent(
            "app.lifecycle.setup.ready",
            $"tabs={_workspace.Tabs.Count} active={_workspace.ActiveId} " +
            $"connected={_net.IsConnected}");
    }

    /// <summary>
    /// Pre-dockspace hook. Base runs layout ApplyDeferred; oomfi stacks
    /// drop-target modifier capture on top for per-frame DnD routing.
    /// </summary>
    protected override void OnFrameBegin()
    {
        base.OnFrameBegin();
        _dnd?.CaptureModifiers();
    }

    /// <summary>
    /// Per-frame GUI hook. Drains deferred actors that must run on the
    /// frame thread (file dialogs, node-image loads, texture uploads).
    /// </summary>
    protected override void OnGui()
    {
        using (_log.TraceSpan("oomfi.frame"))
        {
            using (_log.TraceSpan("oomfi.frame.dialogs"))
            {
                _fileOps?.Drain();
                _nodeRenderer?.DrainImageDialogs();
            }
            _nodeRenderer?.DrainImages();
            _textures?.Drain();
        }
    }

    /// <summary>
    /// Let active prompt overlays pre-claim shortcuts before AppKit
    /// dispatches them. Port of Python ``on_shortcuts``.
    ///
    /// AppKit polls app shortcuts and the global keybind manager before the
    /// node editor gets to render its screen-space prompt overlays. The
    /// delegate therefore has to project last frame's active prompt state
    /// into the shared shortcut broker up front or graph/app undo can still
    /// steal Ctrl+Z from an obviously focused textbox.
    /// </summary>
    public void OnShortcuts() => _nodeRenderer?.RefreshPromptShortcutCapture();

    protected override void OnCleanup()
    {
        _nodeRenderer?.ReleasePromptShortcutCapture();
        OnExit();
    }

    /// <summary>File-drop entry point. Port of Python ``on_file_drop``.</summary>
    public void OnFileDrop(IReadOnlyList<string> paths) => _dnd?.Route(paths);

    /// <summary>Port of Python ``on_exit``.</summary>
    public void OnExit()
    {
        _log.TraceEvent("app.lifecycle.exit.begin", "");
        bool sessionChanged = _workspace?.Session.Capture() ?? false;
        ClearWorkflowFileState();
        _nodeRenderer?.ClearImageState();
        _textures?.ClearState();
        store?.Prefs.SaveAll();
        _log.TraceEvent("app.lifecycle.exit.done",
            $"session_changed={sessionChanged}");
    }
}
