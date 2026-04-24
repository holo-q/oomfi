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
        ["render.frame.app.dialogs"] = 2.0
    };

    /// <summary>
    /// Periodic session checkpoint for crash-tolerant devhost relaunch.
    /// Port of Python ``on_persist_state``. Returns true when session state
    /// changed (and was flushed to the prefs store).
    /// </summary>
    public bool OnPersistState()
    {
        if (_workspace is null) return false;
        bool changed = _workspace.Session.Capture();
        if (changed && store is not null)
            store.Flush(Prefs.Get<WorkflowSessionPrefs>());
        return changed;
    }

    /// <summary>
    /// Port of Python ``on_setup``. AppKit hook — runs once after window +
    /// GL context exist. Wires up windows, keybinds, menus, palette, theme,
    /// chrome rails, layout, server binding, dev services, and bootstrap.
    /// </summary>
    protected override void OnSetup()
    {
        _log.TraceEvent("app.lifecycle.setup.begin", "");

        // Preferences — typed sections live in vibekit's LocalStore and are
        // reached by type through ``Prefs.Get<Foo>()``. No aggregate object
        // is declared on the oomfi side; each section is self-sufficient.
        store = new LocalStore(AppId, FreshLaunch);
        // Run any schema migrations before consumers start reading.
        MigrateLayoutPrefs(
            store.Prefs.Get<LayoutPresetsPrefs>(),
            store.Prefs.Get<ActiveLayoutPrefs>());
        if (_serverAddress is not null)
            store.Prefs.Get<ServerConfig>().Address = _serverAddress;

        notifier     = new Notifier();
        hotReloader  = dev;
        devBridge    = dev?.DevtoolsBridge;
        screenshot   = dev?.Screenshot;
        devUiEnabled = hotReloader is not null || devBridge is not null;

        _keybindStore = new OmfiKeybindStore(Prefs);
        _windowset    = new AppWindowSet(w => OpenWindow(w));

        // ── ComfyUI subsystems ─────────────────────────────────────────
        _nodeRegistry = new NodeRegistry();
        _nodeRenderer     = BuildNodeRenderDelegate();

        // Register reload handlers (Python: on_module_reload loop).
        // C# has no module system equivalent; the keys are Python dotted
        // paths preserved so a future hot-reload bridge can dispatch the
        // same events.
        // TODO wouldn't this be automatic? all this manual hot reload handling we had to do on the python side should come for free with CLR's dedicated support? not sure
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
        // TODO this should be in the render delegate
        _nodeImages = new NodeImageStore(
            notifier!,
            _nodeRegistry,
            _workspace,
            () => _workspace.ActiveId,
            () => _workspace.Active,
            _windowset.GetSelectedEditorNodeId,
            _windowset.ResolveGalleryDragPath,
            null);
        // Workflow file I/O actor — dialog ingress, save/open, startup load.
        _fileOps = new WorkflowSessionOps(
            _workspace,
            _nodeRegistry,
            notifier!,
            _loadPath);

        // Drop router — owns modifier capture and per-path classification
        // policy. Collaborators injected so it never reaches through the shell.
        _dnd = new AppDndHandlers(
            _fileOps,
            _nodeImages,
            notifier!,
            () => Prefs.Get<EditorPrefs>(),
            _nodeRegistry);

        _net = new AppNet(
            Prefs.Get<ServerConfig>().Address,
            _nodeRegistry,
            _workspace,
            _windowset,
            _textures,
            _nodeImages,
            _outputHistory,
            notifier);
        _modelCatalog = new ModelCatalog(
            _net.Client,
            notifier);
        _nodeImages.BindServer(_net);
        _workspace.BindStartupLoad(_fileOps.AutoLoadStartupFile);
        _executionChrome = new OmfiExecutionChromeProvider(_net.ExecutionView);

        _theme            = new OmfiTheme(Prefs, () => null);
        _themeChrome      = new OmfiThemeChromeProvider(_theme);
        _layoutBlueprints = BuiltinLayoutBlueprints;

        CreateWindows();
        ConnectWindows(window);
        ConnectMenus(false, false);
        menuManager?.AddProvider((Vibekit.Platform.Menus.IMenuContributor)this);
        BindMenuTabs(menuManager);
        ConnectPalette([]);
        ConnectTheme(_theme.Apply, _theme.Signature);
        ConnectChromeRails([_themeChrome, _executionChrome]);
        ConnectLayout(
            new OomfiLayoutStore(Prefs),
            BuiltinLayoutBlueprints.ToDictionary(kv => kv.Key, kv => kv.Value));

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
    /// <summary>
    /// Pre-dockspace hook. Layout ApplyDeferred calls DockBuilder* which
    /// must finish before DockSpace() finds the pre-built dock tree.
    /// Drop-modifier capture and shortcut pre-claims also live here.
    /// </summary>
    protected override void OnFrameBegin()
    {
        _dnd?.CaptureModifiers();
        layoutManager?.ApplyDeferred(DockspaceId);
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
        menuManager?.GuiMainBar(() =>
        {
            ChromeRailStrip strip = Rails.CollectChromeRailStrip(chromeRailProviders, ChromeRailSurface.Menu);
            if (strip.Left.Count > 0 || strip.Center.Count > 0 || strip.Right.Count > 0)
            {
                MenubarZones zones = Menubar.Begin();
                Menubar.Items(zones, strip);
            }
        });
        menuKeybinds.Gui();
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
            ChromeRailStrip strip = Rails.CollectChromeRailStrip(chromeRailProviders, ChromeRailSurface.Status);
            if (strip.Center.Count > 0)
                StatusBar.ItemsCenter(strip.Center);
            if (strip.Right.Count > 0)
                StatusBar.ItemsRight(strip.Right);
        }
        StatusBar.End();
        quickPalette?.Gui();
        notifier?.Gui();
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

    private void OnHotReload(ReloadResult result)
    {
        _log.TraceEvent("app.hot_reload",
            $"module={result.ModulePath} classes={string.Join(",", result.ClassesAffected)}");
        DispatchModuleReload(result);
    }

    protected override void OnHotReload(Type[]? updatedTypes)
    {
        base.OnHotReload(updatedTypes);
        ReloadResult result = new()
        {
            ModulePath = updatedTypes is null
                ? "*"
                : string.Join(",", updatedTypes.Select(t => t.FullName ?? t.Name))
        };
        if (updatedTypes is not null)
        {
            foreach (Type type in updatedTypes)
                result.ClassesAffected.Add(type.Name);
        }
        OnHotReload(result);
    }

    /// <summary>Port of Python ``on_exit``.</summary>
    public void OnExit()
    {
        _log.TraceEvent("app.lifecycle.exit.begin", "");
        bool sessionChanged = _workspace?.Session.Capture() ?? false;
        ClearWorkflowFileState();
        _nodeImages?.ClearState();
        _textures?.ClearState();
        store?.Prefs.SaveAll();
        _log.TraceEvent("app.lifecycle.exit.done",
            $"session_changed={sessionChanged}");
    }

    private void ConnectWindows(IReadOnlyList<BaseWindow> windows) => _log.TraceEvent("app.windows.connected", $"count={windows.Count}");

    private void ConnectMenus(bool scan = true, bool quit = true)
    {
        menuManager = new Vibekit.Platform.Menus.MenuManager(menuKeybinds);
        menuManager.RegisterWindows(window);
        if (scan) menuManager.AddProvider((Vibekit.Platform.Menus.IMenuContributor)this);
        _log.TraceEvent("app.menus.connected", $"scan={scan} quit={quit}");
    }

    private void ConnectPalette(IReadOnlyList<IPaletteProvider> providers)
    {
        quickPalette = new QuickPalette();
        foreach (IPaletteProvider provider in providers)
            quickPalette.Register(provider);
        _log.TraceEvent("app.palette.connected", $"providers={providers.Count}");
    }

    private void ConnectTheme(Action apply, Func<string> signatureFn)
    {
        apply();
        _log.TraceEvent("app.theme.connected", $"signature={signatureFn()}");
    }

    private void ConnectChromeRails(IReadOnlyList<ChromeRailProvider> providers)
    {
        chromeRailProviders.Clear();
        foreach (ChromeRailProvider provider in providers)
            chromeRailProviders.Add(provider);
        _log.TraceEvent("app.chrome_rails.connected", $"providers={providers.Count}");
    }

    private void ConnectLayout(
        ILayoutStore store,
        Dictionary<string, LayoutBlueprint> factoryPresets)
    {
        layoutManager = new LayoutManager(this, store, factoryPresets);
        layoutManager.LoadActive();
        _log.TraceEvent("app.layout.connected", $"presets={factoryPresets.Count}");
    }
}
