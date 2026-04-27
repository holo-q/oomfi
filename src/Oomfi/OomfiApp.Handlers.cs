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
        // TODO: session state not ported yet — workspace.Session was the
        // python WorkflowSessionPrefs capture/restore actor. Until the C#
        // session port lands, periodic checkpoint is a no-op.
        return false;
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
    /// Pre-dockspace hook. Base runs layout ApplyDeferred; oomfi stacks
    /// drop-target modifier capture on top for per-frame DnD routing.
    /// </summary>
    protected override void OnFrameBegin()
    {
        base.OnFrameBegin();
        // DnD methods are partial members on OomfiApp itself; no wrapper actor.
        CaptureModifiers();
    }

    /// <summary>
    /// Per-frame GUI hook. Drains deferred actors that must run on the
    /// frame thread (file dialogs, node-image loads, texture uploads).
    /// </summary>
    protected override void OnGUI()
    {
        using (_log.TraceSpan("oomfi.frame"))
        using (_log.TraceSpan("oomfi.frame.dialogs"))
        {
            DrainFileDialogs();
            _nodeRenderer?.DrainImageDialogs();
        }
        _nodeRenderer?.DrainImages();
        _imageArtifacts?.Drain();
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
    public void OnFileDrop(IReadOnlyList<string> paths) => Route(paths);

    /// <summary>Port of Python ``on_exit``.</summary>
    public void OnExit()
    {
        _log.TraceEvent("app.lifecycle.exit.begin", "");
        // TODO: session state not ported yet — workspace.Session capture
        // returns when the C# port lands.
        ClearWorkflowFileState();
        _nodeRenderer?.ClearImageState();
        _imageArtifacts?.ClearState();
        store?.Prefs.SaveAll();
        _log.TraceEvent("app.lifecycle.exit.done", "session_changed=false");
    }
}
