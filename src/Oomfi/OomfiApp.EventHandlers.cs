using Vibekit.Core.Chrome;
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
        ["render.frame.app.dialogs"] = 2.0,
    };

    /// <summary>
    /// Periodic session checkpoint for crash-tolerant devhost relaunch.
    /// Port of Python ``on_persist_state``. Returns true when session state
    /// changed (and was flushed to the prefs store).
    /// </summary>
    public bool OnPersistState()
    {
        if (_workspace is null) return false;
        var changed = _workspace.Session.Capture();
        if (changed && _store is not null)
            _store.Flush(Prefs.Get<WorkflowSessionPrefs>());
        return changed;
    }

    /// <summary>
    /// Port of Python ``on_setup``. AppKit hook — runs once after window +
    /// GL context exist. Wires up windows, keybinds, menus, palette, theme,
    /// chrome rails, layout, server binding, dev services, and bootstrap.
    /// </summary>
    protected override void OnSetup()
    {
        _trace.TraceEvent("app.lifecycle.setup.begin", "");

        // Preferences — typed sections live in vibekit's LocalStore and are
        // reached by type through ``Prefs.Get<Foo>()``. No aggregate object
        // is declared on the oomfi side; each section is self-sufficient.
        _store = new LocalStore(AppId, fresh: FreshLaunch);
        // Run any schema migrations before consumers start reading.
        MigrateLayoutPrefs(
            _store.Prefs.Get<LayoutPresetsPrefs>(),
            _store.Prefs.Get<ActiveLayoutPrefs>());
        if (_serverAddress is not null)
            _store.Prefs.Get<ServerConfig>().Address = _serverAddress;

        _notifier       = new Notifier();
        _hotReloader    = Dev;
        _devtoolsBridge = Dev?.DevtoolsBridge;
        _screenshot     = Dev?.Screenshot;
        _devUiEnabled   = _hotReloader is not null || _devtoolsBridge is not null;

        _keybindStore = new OmfiKeybindStore(Prefs);
        _windowset    = new AppWindowSet(openWindow: w => OpenWindow(w));

        // ── ComfyUI subsystems ─────────────────────────────────────────
        _registry = new NodeRegistry();
        _delegate = BuildNodeRenderDelegate();

        // Register reload handlers (Python: on_module_reload loop).
        // C# has no module system equivalent; the keys are Python dotted
        // paths preserved so a future hot-reload bridge can dispatch the
        // same events.
        OnModuleReload("oomfi.widgets.nodes.comfy_node_render_delegate", OnNodeRenderReload);
        foreach (var modulePath in new[]
                 {
                     "oomfi.windows.nodes.node_editor_window",
                     "oomfi.windows.nodes.runner_gizmo",
                     "oomfi.windows.nodes.queue_gizmo",
                     "oomfi.windows.nodes.node_tools_gizmo",
                 })
        {
            OnModuleReload(modulePath, OnEditorGizmoReload);
        }

        // ── Live workspace ───────────────────────────────────────────
        // The app revolves around one live workspace authority. Session
        // persistence hangs off `workspace.Session` instead of being welded
        // into the live tab/workflow actor.
        _outputHistory = new WorkflowOutputHistory(releaseTexture: TextureLoading.ReleaseTexture);
        _workspace = new AppWorkspace(
            registry: _registry,
            outputHistory: _outputHistory,
            prefs: Prefs,
            windowset: _windowset,
            notifier: _notifier,
            @delegate: _delegate);

        // Media custody actors — constructed directly instead of behind a
        // wrapper surface. OmfiMedia was pure delegation with zero behavior;
        // the Actor Law says "wrapper surfaces are not ownership."
        _textures = new TextureStore(
            outputHistory: _outputHistory,
            activeWorkflowId: () => _workspace.ActiveId);
        // TODO this should be in the render delegate
        _nodeImages = new NodeImageStore(
            notifier: _notifier!,
            registry: _registry,
            workspace: _workspace,
            activeWorkflowId: () => _workspace.ActiveId,
            activeWorkflow: () => _workspace.Active,
            selectedEditorNodeId: _windowset.GetSelectedEditorNodeId,
            resolveGalleryDragPath: _windowset.ResolveGalleryDragPath,
            server: null);
        // Workflow file I/O actor — dialog ingress, save/open, startup load.
        _fileOps = new WorkflowSessionOps(
            workspace: _workspace,
            registry: _registry,
            notifier: _notifier!,
            loadPath: _loadPath);

        // Drop router — owns modifier capture and per-path classification
        // policy. Collaborators injected so it never reaches through the shell.
        _dnd = new AppDndHandlers(
            fileOps: _fileOps,
            nodeImages: _nodeImages,
            notifier: _notifier!,
            editorPrefs: () => Prefs.Get<EditorPrefs>(),
            registry: _registry);

        _net = new AppNet(
            address: Prefs.Get<ServerConfig>().Address,
            registry: _registry,
            workspace: _workspace,
            windowset: _windowset,
            textures: _textures,
            nodeImages: _nodeImages,
            outputHistory: _outputHistory,
            notifier: _notifier);
        _modelCatalog = new ModelCatalog(
            client: _net.Client,
            notifier: _notifier);
        _nodeImages.BindServer(_net);
        _workspace.BindStartupLoad(_fileOps.AutoLoadStartupFile);
        _executionChrome = new OmfiExecutionChromeProvider(_net.ExecutionView);

        _theme            = new OmfiTheme(prefs: Prefs, getRenderer: () => null);
        _themeChrome      = new OmfiThemeChromeProvider(_theme);
        _layoutBlueprints = BuiltinLayoutBlueprints;

        CreateWindows();
        ConnectWindows(Windows);
        ConnectMenus(scan: false, quit: false);
        _menuManager?.AddContributor(this);
        BindMenuTabs(_menuManager);
        ConnectPalette([]);
        ConnectTheme(_theme.Apply, _theme.Signature);
        ConnectChromeRails([_themeChrome, _executionChrome]);
        ConnectLayout(
            new OomfiLayoutStore(Prefs),
            factoryPresets: BuiltinLayoutBlueprints.ToDictionary(kv => kv.Key, kv => kv.Value));

        ReloadKeybinds();

        _net.Bind();
        if (_windowset.console is not null) _net.BindConsole(_windowset.console);

        if (_lifeSeconds is { } life)
        {
            _trace.TraceEvent("app.life_timer.armed", $"seconds={life}");
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(life));
                _trace.TraceEvent("app.life_timer.expired", $"seconds={life}");
                Quit();
            });
        }

        _workspace.Bootstrap();

        if (Prefs.Get<ServerConfig>().AutoConnect)
        {
            _net.Connect();
        }

        _trace.TraceEvent(
            "app.lifecycle.setup.ready",
            $"tabs={_workspace.Tabs.Count} active={_workspace.ActiveId} " +
            $"connected={_net.IsConnected}");
    }

    /// <summary>
    /// <summary>
    /// Pre-dockspace hook. Layout ApplyDeferred calls DockBuilder* which
    /// must finish before DockSpace() finds the pre-built dock tree.
    /// Drop-modifier capture and shortcut pre-claims also live here.
    /// </summary>
    protected override void OnFrameBegin()
    {
        _dnd?.CaptureModifiers();
        _layoutManager?.ApplyDeferred(DockspaceId);
    }

    /// <summary>
    /// Main menu bar — renders between the dockspace and windows so
    /// the bar sits above the dock area. Uses BeginMainMenuBar for a
    /// viewport-level bar. Chrome rail providers contribute right-side
    /// indicators (execution status, theme mode, etc.) via the shared
    /// ChromeRailItem model.
    /// </summary>
    protected override void OnMainMenu()
    {
        _menuManager?.GuiMainBar(after: () =>
        {
            var strip = Rails.CollectChromeRailStrip(_chromeRailProviders, ChromeRailSurface.Menu);
            if (strip.Left.Count > 0 || strip.Center.Count > 0 || strip.Right.Count > 0)
            {
                var zones = Menubar.Begin();
                Menubar.Items(zones, strip);
            }
        });
        _menuKeybinds.Gui();
    }

    /// <summary>
    /// Per-frame GUI hook. Drains deferred actors that must run on the
    /// frame thread (file dialogs, node-image loads, texture uploads).
    /// </summary>
    protected override void OnGui()
    {
        using (_trace.TraceSpan("oomfi.frame"))
        {
            using (_trace.TraceSpan("oomfi.frame.dialogs"))
            {
                _fileOps?.Drain();
                _nodeImages?.DrainDialogs();
            }
            _nodeImages?.Drain();
            _textures?.Drain();
        }
    }

    /// <summary>
    /// Post-frame overlay: status bar (bottom-pinned with chrome rail
    /// items), toasts, quick palette — everything that paints on top.
    /// </summary>
    protected override void OnFrameEnd()
    {
        if (StatusBar.Begin())
        {
            var strip = Rails.CollectChromeRailStrip(_chromeRailProviders, ChromeRailSurface.Status);
            if (strip.Center.Count > 0)
                StatusBar.ItemsCenter(strip.Center);
            if (strip.Right.Count > 0)
                StatusBar.ItemsRight(strip.Right);
        }
        StatusBar.End();
        _quickPalette?.Gui();
        _notifier?.Gui();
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
    public void OnShortcuts()
    {
        _delegate?.RefreshPromptShortcutCapture();
    }

    protected override void OnCleanup()
    {
        _delegate?.ReleasePromptShortcutCapture();
        OnExit();
    }

    /// <summary>File-drop entry point. Port of Python ``on_file_drop``.</summary>
    public void OnFileDrop(IReadOnlyList<string> paths) => _dnd?.Route(paths);

    private void OnHotReload(ReloadResult result)
    {
        _trace.TraceEvent("app.hot_reload",
            $"module={result.ModulePath} classes={string.Join(",", result.ClassesAffected)}");
        DispatchModuleReload(result);
    }

    protected override void OnHotReload(Type[]? updatedTypes)
    {
        base.OnHotReload(updatedTypes);
        var result = new ReloadResult
        {
            ModulePath = updatedTypes is null
                ? "*"
                : string.Join(",", updatedTypes.Select(t => t.FullName ?? t.Name)),
        };
        if (updatedTypes is not null)
        {
            foreach (var type in updatedTypes)
                result.ClassesAffected.Add(type.Name);
        }
        OnHotReload(result);
    }

    /// <summary>Port of Python ``on_exit``.</summary>
    public void OnExit()
    {
        _trace.TraceEvent("app.lifecycle.exit.begin", "");
        var sessionChanged = _workspace?.Session.Capture() ?? false;
        ClearWorkflowFileState();
        _nodeImages?.ClearState();
        _textures?.ClearState();
        _store?.Prefs.SaveAll();
        _trace.TraceEvent("app.lifecycle.exit.done",
            $"session_changed={sessionChanged}");
    }

    private void ConnectWindows(IReadOnlyList<BaseWindow> windows)
    {
        _trace.TraceEvent("app.windows.connected", $"count={windows.Count}");
    }

    private void ConnectMenus(bool scan = true, bool quit = true)
    {
        _menuManager = new Vibekit.Platform.Menus.MenuManager(_menuKeybinds);
        _menuManager.RegisterWindows(Windows);
        if (scan) _menuManager.AddContributor(this);
        _trace.TraceEvent("app.menus.connected", $"scan={scan} quit={quit}");
    }

    private void ConnectPalette(IReadOnlyList<IPaletteProvider> providers)
    {
        _quickPalette = new QuickPalette();
        foreach (var provider in providers)
            _quickPalette.Register(provider);
        _trace.TraceEvent("app.palette.connected", $"providers={providers.Count}");
    }

    private void ConnectTheme(Action apply, Func<string> signatureFn)
    {
        apply();
        _trace.TraceEvent("app.theme.connected", $"signature={signatureFn()}");
    }

    private void ConnectChromeRails(IReadOnlyList<ChromeRailProvider> providers)
    {
        _chromeRailProviders.Clear();
        foreach (var provider in providers)
            _chromeRailProviders.Add(provider);
        _trace.TraceEvent("app.chrome_rails.connected", $"providers={providers.Count}");
    }

    private void ConnectLayout(
        ILayoutStore store,
        Dictionary<string, LayoutBlueprint> factoryPresets)
    {
        _layoutManager = new LayoutManager(this, store, factoryPresets);
        _layoutManager.LoadActive();
        _trace.TraceEvent("app.layout.connected", $"presets={factoryPresets.Count}");
    }
}
