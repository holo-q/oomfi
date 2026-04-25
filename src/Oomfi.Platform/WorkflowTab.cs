using Oomfi.Platform;


namespace Oomfi;

public class WorkflowTab : WorkspaceTab
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(WorkflowTab));

    public readonly WorkflowGraph graph;

    public INotifier? notifier;

    private string? _pendingSavePath;

    private readonly Action<Action<string>>? _saveFileDialog;

    public WorkflowTab(WorkflowGraph graph)
    {
        this.graph = graph;
    }

    public object GetMissingNodeTypes()
    {
        throw new NotImplementedException();
    }

    public Dictionary<string, object?> ToFormatAPI()
    {
        throw new NotImplementedException();
    }

    /// <summary>Save to current path, or fall through to save_as if no path set.</summary>
    public void Save()
    {
        string? path = savePath;
        if (string.IsNullOrEmpty(path))
        {
            _log.TraceEvent("workflow.save.routed", "save_as");
            SaveAs();
            return;
        }
        _log.TraceEvent("workflow.save.routed", $"save path={path}");
        WriteTo(path);
    }

    public void SaveAs()
    {
        void AcceptSavePath(string path)
        {
            _pendingSavePath = path;
            _log.TraceEvent("workflow.dialog.selected", $"save_as path={path}");
        }

        _log.TraceEvent("workflow.dialog.requested", "save_as");
        if (_saveFileDialog is null)
        {
            _log.TraceWarn("workflow.dialog.not_connected", "save_as");
            notifier?.Push("Save dialog is not connected", 3.0);
            return;
        }
        try
        {
            _saveFileDialog(AcceptSavePath);
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.dialog.save_as.failed", exc.GetType().Name);
            notifier?.Push($"Save dialog failed: {exc.Message}", 5.0);
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Per-frame drain — consumes async dialog results on the GUI thread
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Drain pending file dialog results each frame.</summary>
    public void Drain()
    {
        if (_pendingSavePath is not null)
        {
            string? path = _pendingSavePath;
            _pendingSavePath = null;
            _log.TraceEvent("workflow.dialog.accepted", $"save_as path={path}");
            WriteTo(path);
        }
    }

    /// <summary>Reset pending dialog state on exit.</summary>
    public void ClearState()
    {
        _pendingSavePath = null;
    }

    // ════════════════════════════════════════════════════════════════════
    // Private — dialog callbacks + save implementation
    // ════════════════════════════════════════════════════════════════════

    private void WriteTo(string path)
    {
        try
        {
            WorkflowIO.SaveWorkflow(graph, path);
            savePath = path;
            _log.TraceEvent("workflow.save.completed", path);
            notifier?.Push($"Saved: {path}", 3.0);
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.save.failed", exc.GetType().Name);
            notifier?.Push($"Save failed: {exc.Message}", 5.0);
        }
    }
}
