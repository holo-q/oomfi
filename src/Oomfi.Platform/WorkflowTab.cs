using Oomfi.Platform;


namespace Oomfi;

public class WorkflowTab : WorkspaceTab, IDisposable, INodeProvider
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(WorkflowTab));

    public readonly WorkflowGraph graph;
    private readonly Dictionary<string, NodeDef> _fallbackTypes = new(StringComparer.Ordinal);

    public INotifier? notifier;
    public Action<WorkflowGraph, string>? saveWorkflow;
    public NodeCatalog? nodeCatalog;

    // Workflow-local output/run timeline. Cross-tab routing lives on
    // OomfiWorkspace; renderer texture lifetime and transient live previews are
    // held by WorkflowOutputImages so history stays metadata-only.
    public readonly List<NodeOutput>                outputs = [];
    public readonly Dictionary<PromptId, PromptRun> runs    = new();

    public OutputId?   selectedOutput;
    public int         outputVersion;

    private string? _pendingSavePath;
    private int     _nextOutputOrdinal;

    private readonly Action<Action<string>>? _saveFileDialog;

    public WorkflowTab(WorkflowGraph graph)
    {
        this.graph = graph;
        this.graph.SetNodeProvider(this);
    }

    /// <summary>
    /// Missing-node schemas are workflow-tab state, not graph topology. WorkflowIO
    /// synthesizes them at the serde boundary; this owner keeps them available for
    /// editor rendering and for save-time named-pin to output-index conversion.
    /// </summary>
    public IReadOnlyDictionary<string, NodeDef> FallbackTypes => _fallbackTypes;

    public void ReplaceFallbackTypes(IReadOnlyDictionary<string, NodeDef> fallbackTypes)
    {
        _fallbackTypes.Clear();
        foreach ((string typeId, NodeDef def) in fallbackTypes)
            _fallbackTypes[typeId] = def;
    }

    public NodeDef? GetNodeDef(NodeTypeKey type)
    {
        string typeId = type;
        return nodeCatalog?.GetNodeDef(type) ?? _fallbackTypes.GetValueOrDefault(typeId);
    }

    public IReadOnlyList<NodeDef> GetNodeDefs()
    {
        List<NodeDef> defs = nodeCatalog?.GetNodeDefs().ToList() ?? [];
        HashSet<string> seen = defs.Select(t => t.TypeId).ToHashSet(StringComparer.Ordinal);
        foreach ((string typeId, NodeDef def) in _fallbackTypes)
        {
            if (seen.Add(typeId))
                defs.Add(def);
        }
        return defs;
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

        _log.TraceEvent("workflow.output.added", $"workflow={ID} output={entry.output}");
        return entry;
    }

    public void RecordLivePreview(PromptId? prompt, double createdAt)
    {
        outputVersion++;
        if (prompt is { } promptId && GetRun(promptId) is { } run)
            run.lastPreviewAt = createdAt;

        _log.TraceEvent("workflow.preview.recorded", $"workflow={ID} prompt={prompt}");
    }

    public PromptId? LatestRunningPrompt()
    {
        PromptRun? latest = null;
        foreach (PromptRun run in runs.Values)
        {
            if (run.finishedAt is not null) continue;
            if (latest is null || (run.startedAt ?? run.queuedAt) > (latest.startedAt ?? latest.queuedAt))
                latest = run;
        }
        return latest?.prompt;
    }

    public PromptId? LatestPreviewPrompt()
    {
        PromptRun? latest = null;
        foreach (PromptRun run in runs.Values)
        {
            if (run.lastPreviewAt is null) continue;
            if (latest is null || run.lastPreviewAt.Value > latest.lastPreviewAt!.Value)
                latest = run;
        }
        return latest?.prompt;
    }

    public IReadOnlyList<NodeOutput> Entries() => outputs;

    public NodeOutput? DisplayEntry() =>
        SelectedOutput() ?? (outputs.Count > 0 ? outputs[^1] : null);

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
        runs.Remove(prompt);
        outputVersion++;
        _log.TraceEvent("workflow.prompt.outputs.removed", $"workflow={ID} prompt={prompt} count={removed.Count}");
        return removed;
    }

    public Dictionary<string, object?> ToFormatAPI(NodeCatalog catalog) =>
        WorkflowIO.WorkflowToApiFormat(graph, catalog, FallbackTypes);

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
        outputs.Clear();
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
