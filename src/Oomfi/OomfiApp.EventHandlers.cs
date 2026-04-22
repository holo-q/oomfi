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
        ["render.frame.app"] = 4.0,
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
        _store = new LocalStore(AppId);
        // Run any schema migrations before consumers start reading.
        MigrateLayoutPrefs(
            _store.Prefs.Get<LayoutPresetsPrefs>(),
            _store.Prefs.Get<ActiveLayoutPrefs>());
        if (_serverAddress is not null)
            _store.Prefs.Get<ServerConfig>().Address = _serverAddress;

        // TODO[integration]: AppKit.dev subsystem (hot_reloader, devtools_bridge,
        // screenshot) ports land later. The flag stays off until wired.
        _devUiEnabled = _hotReloader is not null || _devtoolsBridge is not null;

        _keybindStore = new OmfiKeybindStore(Prefs);
        _windowset = new AppWindowSet(openWindow: w => OpenWindow(w));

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
        // TODO[integration]: TextureStore.ReleaseTexture hasn't been ported
        // yet (lives in Vibekit.Render; δ4 may own it). WorkflowOutputHistory
        // accepts a null releaseTexture — textures just leak until reclaimed
        // on shutdown. Once the texture module lands, wire the delegate here.
        _outputHistory = new WorkflowOutputHistory(releaseTexture: null);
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
            activeWorkflow: () => _workspace.Workflow,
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

        _theme = new OmfiTheme(prefs: Prefs, getRenderer: () => null /* TODO[integration] */);
        _themeChrome = new OmfiThemeChromeProvider(_theme);
        _layoutBlueprints = BuiltinLayoutBlueprints;

        CreateWindows();
        // TODO[integration]: connect_windows / connect_menus / connect_palette
        // / connect_theme / connect_chrome_rails / connect_layout are AppKit
        // methods whose C# equivalents do not yet exist. Call into them
        // here once they land.

        ReloadKeybinds();

        _net.Bind();
        if (_windowset.Console is not null) _net.BindConsole(_windowset.Console);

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
    /// Per-frame GUI hook. Port of Python ``on_gui``. Captures drop
    /// modifiers and drains deferred actors that must run on the frame
    /// thread (file dialogs, node-image loads, texture uploads).
    /// </summary>
    protected override void OnGui()
    {
        _dnd?.CaptureModifiers();

        // Frame-span thresholds — each span only emits when the category's
        // trace plane is armed and its threshold would be crossed.
        using (_trace.TraceSpan("oomfi.frame"))
        {
            using (_trace.TraceSpan("oomfi.frame.dialogs"))
            {
                _fileOps?.Drain();
                _nodeImages?.DrainDialogs();  // TODO this should be handled in the render delegate
            }
            _nodeImages?.Drain();  // TODO this should be handled in the render delegate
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
    public void OnShortcuts()
    {
        _delegate?.RefreshPromptShortcutCapture();
        // TODO[integration]: call base AppKit.OnShortcuts() once it exists.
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
}
