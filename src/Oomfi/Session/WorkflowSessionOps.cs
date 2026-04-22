// TODO[integration]: IAppWorkspace lives in this file alongside
// WorkspaceSession. The notifier interface is a small contract for push
// notifications; the real GUI implementation will live in Oomfi.Gui.
// Native file-dialog plumbing (open_file / save_file) will arrive from
// a Vibekit filesystem widget sibling port — for now this class exposes
// the public API surface and leaves dialog invocation behind
// NotImplementedException.
using Oomfi.Platform;
using Oomfi.Platform;

namespace Oomfi;

/// <summary>
/// Workflow file I/O actor — open, save, startup load, dialog drain.
///
/// <para>
/// Async ingress pattern: native file dialogs deliver paths via callbacks
/// on background threads. <see cref="AcceptOpenPath"/> /
/// <see cref="AcceptSavePath"/> stage the result into a pending slot;
/// the main thread calls <see cref="Drain"/> each frame to consume them.
/// This keeps all workspace mutation on the GUI thread.
/// </para>
///
/// Direct port of Python
/// <c>oomfi.session.workflow_session_ops.WorkflowSessionOps</c>.
/// </summary>
public sealed class WorkflowSessionOps
{
    static readonly TraceLogger _trace = TraceLogger.Get("oomfi.workflow_session_ops");

    readonly ISessionOpsWorkspace _workspace;
    readonly NodeRegistry _registry;
    readonly INotifier _notifier;

    string? _startupLoadPath;
    string? _pendingOpenPath;
    string? _pendingSavePath;

    public WorkflowSessionOps(
        ISessionOpsWorkspace workspace,
        NodeRegistry registry,
        INotifier notifier,
        string? loadPath = null)
    {
        _workspace       = workspace;
        _registry        = registry;
        _notifier        = notifier;
        _startupLoadPath = loadPath;
    }

    // ════════════════════════════════════════════════════════════════════
    // Startup load
    // ════════════════════════════════════════════════════════════════════

    /// <summary>True when a CLI <c>--load</c> path is still pending consumption.</summary>
    public bool HasStartupLoad => _startupLoadPath is not null;

    public string? ConsumeStartupLoadPath()
    {
        var path = _startupLoadPath;
        _startupLoadPath = null;
        return path;
    }

    /// <summary>Load the CLI <c>--load</c> file after server connect.</summary>
    public void AutoLoadStartupFile()
    {
        var path = ConsumeStartupLoadPath();
        if (path is null) return;

        using var span = _trace.TraceSpan("workflow.startup_load");
        var suffix = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            if (suffix == ".png")
                OpenFromPng(path);
            else if (suffix == ".json")
                Open(path);
            else
            {
                _trace.TraceWarn("workflow.startup_load.unsupported", suffix);
                _notifier.Push($"Unsupported: {suffix}", 3.0);
            }
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.startup_load.failed", exc.GetType().Name);
            _notifier.Push($"Load failed: {exc.Message}", 5.0);
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Open / Save commands
    // ════════════════════════════════════════════════════════════════════

    public void OpenPicker()
    {
        _trace.TraceEvent("workflow.dialog.requested", "open");
        // TODO[integration]: Vibekit.Platform filesystem dialog wrapper.
        throw new NotImplementedException("cross-worker: native file dialog not yet ported.");
    }

    /// <summary>Save to current path, or fall through to save_as if no path set.</summary>
    public void Save()
    {
        var workflow = _workspace.Workflow;
        if (workflow is null) return;
        var path = _workspace.LastSavePath;
        if (string.IsNullOrEmpty(path))
        {
            _trace.TraceEvent("workflow.save.routed", "save_as");
            SaveAs();
            return;
        }
        _trace.TraceEvent("workflow.save.routed", $"save path={path}");
        SaveTo(path);
    }

    public void SaveAs()
    {
        _trace.TraceEvent("workflow.dialog.requested", "save_as");
        // TODO[integration]: Vibekit.Platform filesystem dialog wrapper.
        throw new NotImplementedException("cross-worker: native file dialog not yet ported.");
    }

    /// <summary>Open a JSON workflow file into a new workspace tab.</summary>
    public bool Open(string path)
    {
        try
        {
            var wf = WorkflowIO.LoadWorkflow(path, _registry);
            var stem = Path.GetFileNameWithoutExtension(path);
            var tab = _workspace.Create(stem, wf, savePath: path);
            _trace.TraceEvent("workflow.open.loaded", $"path={path} id={tab.Id}");
            _notifier.Push($"Opened: {path}", 3.0);
            return true;
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.open.failed", exc.GetType().Name);
            _notifier.Push($"Open failed: {exc.Message}", 5.0);
            return false;
        }
    }

    /// <summary>Load a workflow embedded in a PNG image, or open a pre-parsed one.</summary>
    public bool OpenFromPng(string path, WorkflowGraph? workflow = null)
    {
        using var span = _trace.TraceSpan("workflow.open_png");
        try
        {
            var wf = workflow ?? WorkflowIO.LoadWorkflowFromPng(path, _registry);
            if (wf is null)
            {
                _trace.TraceEvent("workflow.open_png.missing", path);
                _notifier.Push("No workflow found in image", 3.0);
                return false;
            }
            var stem = Path.GetFileNameWithoutExtension(path);
            var tab = _workspace.Create(stem, wf);
            _trace.TraceEvent("workflow.open_png.loaded", $"path={path} id={tab.Id}");
            _notifier.Push($"Loaded workflow from {Path.GetFileName(path)}", 3.0);
            return true;
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.open_png.failed", exc.GetType().Name);
            _notifier.Push($"Load failed: {exc.Message}", 5.0);
            return false;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Gallery drop — open workflow from gallery drag payload
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Handle a gallery drag payload by resolving the path and opening it.</summary>
    public void OpenGalleryDrop(int dragId, Func<int, string?> resolvePath)
    {
        var path = resolvePath(dragId);
        _trace.TraceEvent("workflow.gallery_drop", $"drag_id={dragId} path={path}");
        if (path is not null) OpenFromPng(path);
    }

    // ════════════════════════════════════════════════════════════════════
    // Per-frame drain — consumes async dialog results on the GUI thread
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Drain pending file dialog results each frame.</summary>
    public void Drain()
    {
        if (_pendingOpenPath is not null)
        {
            var path = _pendingOpenPath;
            _pendingOpenPath = null;
            _trace.TraceEvent("workflow.dialog.accepted", $"open path={path}");
            Open(path);
        }

        if (_pendingSavePath is not null)
        {
            var path = _pendingSavePath;
            _pendingSavePath = null;
            _trace.TraceEvent("workflow.dialog.accepted", $"save_as path={path}");
            SaveTo(path);
        }
    }

    /// <summary>Reset pending dialog state on exit.</summary>
    public void ClearState()
    {
        _pendingOpenPath = null;
        _pendingSavePath = null;
    }

    // ════════════════════════════════════════════════════════════════════
    // Private — dialog callbacks + save implementation
    // ════════════════════════════════════════════════════════════════════

    internal void AcceptOpenPath(string path)
    {
        _pendingOpenPath = path;
        _trace.TraceEvent("workflow.dialog.selected", $"open path={path}");
    }

    internal void AcceptSavePath(string path)
    {
        _pendingSavePath = path;
        _trace.TraceEvent("workflow.dialog.selected", $"save_as path={path}");
    }

    void SaveTo(string path)
    {
        var workflow = _workspace.Workflow;
        if (workflow is null) return;
        try
        {
            WorkflowIO.SaveWorkflow(workflow, path);
            _workspace.LastSavePath = path;
            _trace.TraceEvent("workflow.save.completed", path);
            _notifier.Push($"Saved: {path}", 3.0);
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.save.failed", exc.GetType().Name);
            _notifier.Push($"Save failed: {exc.Message}", 5.0);
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────
// Collaboration seams — WorkflowSessionOps is injected at construction,
// no app-shell backpack. Narrower than IAppWorkspace: this actor only
// needs the active workflow, the last save path, and tab creation.
// ─────────────────────────────────────────────────────────────────────────

/// <summary>
/// Narrower workspace surface for <see cref="WorkflowSessionOps"/>. This
/// actor only needs the active workflow, the last save path, and tab
/// creation — much smaller than <see cref="IAppWorkspace"/>, so we keep
/// it separate to match the dependency inversion pattern in the Python
/// original where <c>workspace</c> is injected as a duck-typed object.
/// </summary>
public interface ISessionOpsWorkspace
{
    WorkflowGraph? Workflow { get; }
    string? LastSavePath { get; set; }
    string? ActiveId { get; }
    WorkflowTab Create(string name, WorkflowGraph workflow, string? savePath = null);
}

// (Previous Oomfi-local INotifier stub lived here. Folded into
// Vibekit.Core.Chrome.INotifier — see GlobalUsings.cs. The interface now
// carries Push/Dismiss/Clear; WorkflowSessionOps only needs Push.)
