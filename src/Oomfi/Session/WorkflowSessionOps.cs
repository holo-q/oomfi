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
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.session.ops");

    private readonly AppWorkspace            _workspace;
    private readonly NodeRegistry            _registry;
    private readonly INotifier               _notifier;
    private readonly Action<Action<string>>? _openFileDialog;
    private readonly Action<Action<string>>? _saveFileDialog;

    private string? _startupLoadPath;
    private string? _pendingOpenPath;
    private string? _pendingSavePath;

    public WorkflowSessionOps(
        AppWorkspace workspace,
        NodeRegistry registry,
        INotifier notifier,
        string? loadPath = null,
        Action<Action<string>>? openFileDialog = null,
        Action<Action<string>>? saveFileDialog = null)
    {
        _workspace       = workspace;
        _registry        = registry;
        _notifier        = notifier;
        _startupLoadPath = loadPath;
        _openFileDialog  = openFileDialog;
        _saveFileDialog  = saveFileDialog;
    }

    // ════════════════════════════════════════════════════════════════════
    // Startup load
    // ════════════════════════════════════════════════════════════════════

    /// <summary>True when a CLI <c>--load</c> path is still pending consumption.</summary>
    public bool HasStartupLoad => _startupLoadPath is not null;

    public string? ConsumeStartupLoadPath()
    {
        string? path = _startupLoadPath;
        _startupLoadPath = null;
        return path;
    }

    /// <summary>Load the CLI <c>--load</c> file after server connect.</summary>
    public void AutoLoadStartupFile()
    {
        string? path = ConsumeStartupLoadPath();
        if (path is null) return;

        using IDisposable span   = _trace.TraceSpan("workflow.startup_load");
        string               suffix = Path.GetExtension(path).ToLowerInvariant();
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
        if (_openFileDialog is null)
        {
            _trace.TraceWarn("workflow.dialog.not_connected", "open");
            _notifier.Push("Open dialog is not connected", 3.0);
            return;
        }
        try
        {
            _openFileDialog(AcceptOpenPath);
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.dialog.open.failed", exc.GetType().Name);
            _notifier.Push($"Open dialog failed: {exc.Message}", 5.0);
        }
    }

    /// <summary>Save to current path, or fall through to save_as if no path set.</summary>
    public void Save()
    {
        WorkflowGraph? workflow = _workspace.Workflow;
        if (workflow is null) return;
        string? path = _workspace.LastSavePath;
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
        if (_workspace.Workflow is null) return;
        if (_saveFileDialog is null)
        {
            _trace.TraceWarn("workflow.dialog.not_connected", "save_as");
            _notifier.Push("Save dialog is not connected", 3.0);
            return;
        }
        try
        {
            _saveFileDialog(AcceptSavePath);
        }
        catch (Exception exc)
        {
            _trace.TraceErr("workflow.dialog.save_as.failed", exc.GetType().Name);
            _notifier.Push($"Save dialog failed: {exc.Message}", 5.0);
        }
    }

    /// <summary>Open a JSON workflow file into a new workspace tab.</summary>
    public bool Open(string path)
    {
        try
        {
            WorkflowGraph wf   = WorkflowIo.LoadWorkflow(path, _registry);
            string           stem = Path.GetFileNameWithoutExtension(path);
            WorkflowTab   tab  = _workspace.Create(stem, wf, path);
            _trace.TraceEvent("workflow.open.loaded", $"path={path} id={tab.ID}");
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
        using IDisposable span = _trace.TraceSpan("workflow.open_png");
        try
        {
            WorkflowGraph? wf = workflow ?? WorkflowIo.LoadWorkflowFromPng(path, _registry);
            if (wf is null)
            {
                _trace.TraceEvent("workflow.open_png.missing", path);
                _notifier.Push("No workflow found in image", 3.0);
                return false;
            }
            string         stem = Path.GetFileNameWithoutExtension(path);
            WorkflowTab tab  = _workspace.Create(stem, wf);
            _trace.TraceEvent("workflow.open_png.loaded", $"path={path} id={tab.ID}");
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
        string? path = resolvePath(dragId);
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
            string? path = _pendingOpenPath;
            _pendingOpenPath = null;
            _trace.TraceEvent("workflow.dialog.accepted", $"open path={path}");
            Open(path);
        }

        if (_pendingSavePath is not null)
        {
            string? path = _pendingSavePath;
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

    private void SaveTo(string path)
    {
        WorkflowGraph? workflow = _workspace.Workflow;
        if (workflow is null) return;
        try
        {
            WorkflowIo.SaveWorkflow(workflow, path);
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

// (Narrower ISessionOpsWorkspace interface deleted — WorkflowSessionOps now
// takes the concrete AppWorkspace directly. Same rationale as the
// IAppWorkspace collapse: both live in the same assembly, so the
// placeholder buys no real decoupling.)

// (Previous Oomfi-local INotifier stub lived here. Folded into
// Vibekit.Core.Chrome.INotifier — see GlobalUsings.cs. The interface now
// carries Push/Dismiss/Clear; WorkflowSessionOps only needs Push.)
