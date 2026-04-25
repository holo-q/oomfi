using Oomfi.Platform;
using Vibekit.Core.Render;


namespace Oomfi;

public class WorkflowTab : WorkspaceTab, IDisposable
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(WorkflowTab));

    public readonly WorkflowGraph graph;

    public INotifier? notifier;
    public Action<WorkflowGraph, string>? saveWorkflow;

    // Workflow-local output/run timeline. Cross-tab routing lives on
    // OomfiWorkspace; renderer texture lifetime is held by each NodeOutput.
    // Keeping this state on the tab makes the tab the owner of its own generated
    // history instead of mirroring workflow IDs through a second workspace-shaped
    // store.
    public readonly List<NodeOutput>                outputs = [];
    public readonly Dictionary<PromptId, PromptRun> runs    = new();

    public NodeOutput? livePreview;
    public OutputId?   selectedOutput;
    public int         outputVersion;

    private string? _pendingSavePath;
    private int     _nextOutputOrdinal;

    private readonly Action<Action<string>>? _saveFileDialog;

    public WorkflowTab(WorkflowGraph graph)
    {
        this.graph = graph;
    }

    public HashSet<string> GetMissingNodeTypes(NodeCatalog catalog) =>
        WorkflowIO.GetMissingNodeTypes(graph, catalog);

    public PromptRun AddPrompt(PromptId prompt, int? queueNumber = null)
    {
        if (prompt.IsEmpty)
            throw new ArgumentException("Cannot add an empty prompt.", nameof(prompt));
        if (runs.TryGetValue(prompt, out PromptRun? existing))
        {
            _log.TraceWarn("workflow.prompt.add.duplicate", $"workflow={ID} prompt={prompt}");
            return existing;
        }

        PromptRun run = new()
        {
            prompt      = prompt,
            workflow    = WorkflowId.From(ID),
            ordinal     = _nextOutputOrdinal++,
            queueNumber = queueNumber
        };
        runs[prompt] = run;
        _log.TraceEvent("workflow.prompt.added", $"workflow={ID} prompt={prompt}");
        return run;
    }

    public PromptRun? GetRun(PromptId? prompt) =>
        prompt is not { } promptId ? null : runs.GetValueOrDefault(promptId);

    public NodeOutput AddOutput(
        TextureRef texture,
        int width,
        int height,
        string filename,
        PromptId? prompt = null,
        NodeId? outputNode = null,
        byte[]? imageBytes = null)
    {
        NodeOutput entry = new()
        {
            workflow   = WorkflowId.From(ID),
            prompt     = prompt,
            node       = outputNode,
            ordinal    = _nextOutputOrdinal++,
            texture    = texture,
            width      = width,
            height     = height,
            filename   = filename,
            imageBytes = imageBytes
        };
        outputs.Add(entry);
        selectedOutput = entry.output;
        outputVersion++;

        if (prompt is { } promptId && !promptId.IsEmpty)
        {
            PromptRun run = GetRun(promptId) ?? AddPrompt(promptId);
            run.outputs.Add(entry.output);
            run.lastOutputAt = entry.createdAt;
        }

        livePreview?.Dispose();
        livePreview = null;
        _log.TraceEvent("workflow.output.added", $"workflow={ID} output={entry.output}");
        return entry;
    }

    public NodeOutput SetLivePreview(
        TextureRef texture,
        int width,
        int height,
        PromptId? prompt = null,
        NodeId? node = null,
        byte[]? imageBytes = null)
    {
        NodeOutput entry = new()
        {
            workflow   = WorkflowId.From(ID),
            prompt     = prompt,
            node       = node,
            ordinal    = _nextOutputOrdinal++,
            texture    = texture,
            width      = width,
            height     = height,
            filename   = "preview.jpg",
            imageBytes = imageBytes
        };
        livePreview?.Dispose();
        livePreview = entry;
        outputVersion++;

        if (prompt is { } promptId && GetRun(promptId) is { } run)
            run.lastPreviewAt = entry.createdAt;

        _log.TraceEvent("workflow.preview.set", $"workflow={ID} output={entry.output}");
        return entry;
    }

    public IReadOnlyList<NodeOutput> Entries() => outputs;

    public NodeOutput? DisplayEntry() =>
        livePreview ?? SelectedOutput() ?? (outputs.Count > 0 ? outputs[^1] : null);

    public NodeOutput? SelectedOutput()
    {
        if (selectedOutput is { } selected)
            for (int i = outputs.Count - 1; i >= 0; i--)
                if (outputs[i].output == selected)
                    return outputs[i];
        return null;
    }

    public bool SelectOutput(OutputId output)
    {
        for (int i = 0; i < outputs.Count; i++)
        {
            if (outputs[i].output != output) continue;
            selectedOutput = output;
            _log.TraceEvent("workflow.output.selected", $"workflow={ID} output={output}");
            return true;
        }
        return false;
    }

    public NodeOutput? GetOutput(OutputId output)
    {
        if (livePreview?.output == output) return livePreview;
        for (int i = outputs.Count - 1; i >= 0; i--)
            if (outputs[i].output == output)
                return outputs[i];
        return null;
    }

    public NodeOutput? LatestOutputForNode(NodeId node)
    {
        for (int i = outputs.Count - 1; i >= 0; i--)
            if (outputs[i].node == node)
                return outputs[i];
        return null;
    }

    internal List<NodeOutput> RemoveEntriesForPrompt(PromptId prompt)
    {
        List<NodeOutput> removed = outputs.Where(entry => entry.prompt == prompt).ToList();
        if (removed.Count == 0)
        {
            runs.Remove(prompt);
            return removed;
        }

        HashSet<OutputId> doomed = removed.Select(entry => entry.output).ToHashSet();
        outputs.RemoveAll(entry => doomed.Contains(entry.output));
        if (selectedOutput is { } selected && doomed.Contains(selected))
            selectedOutput = outputs.Count > 0 ? outputs[^1].output : null;
        if (livePreview?.prompt == prompt)
        {
            livePreview.Dispose();
            livePreview = null;
        }
        runs.Remove(prompt);
        outputVersion++;
        _log.TraceEvent("workflow.prompt.outputs.removed", $"workflow={ID} prompt={prompt} count={removed.Count}");
        return removed;
    }

    public Dictionary<string, object?> ToFormatAPI(NodeCatalog catalog) =>
        WorkflowIO.WorkflowToApiFormat(graph, catalog);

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

    public void Dispose()
    {
        foreach (NodeOutput output in outputs)
            output.Dispose();
        outputs.Clear();
        livePreview?.Dispose();
        livePreview = null;
        runs.Clear();
        selectedOutput = null;
        outputVersion++;
    }

    // ════════════════════════════════════════════════════════════════════
    // Private — dialog callbacks + save implementation
    // ════════════════════════════════════════════════════════════════════

    private void WriteTo(string path)
    {
        try
        {
            if (saveWorkflow is null)
            {
                _log.TraceWarn("workflow.save.not_connected", path);
                notifier?.Push("Save is not connected", 3.0);
                return;
            }
            saveWorkflow(graph, path);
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
