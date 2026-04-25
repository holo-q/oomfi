namespace Oomfi;

// TODO we can probably merge WorkflowState into WorkflowTab and most of this interface ollapses into a subset of the workspace interface

/// <summary>
/// Manages workflow runs and histories
/// Pure data management, no UI/UX involved
/// </summary>
public sealed class NodeOutputStore
{
    /// <summary>
    /// Output timeline for one workflow tab.
    /// </summary>
    public sealed class WorkflowState
    {
        public required WorkflowId workflow { get; init; }

        // Runtime slots. Not persisted (WorkflowOutputHistory mutates these
        // in place as live previews and final outputs stream in), not in the
        // JSON source-gen context, so fields per project convention.
        public List<NodeOutput> outputs = [];
        public NodeOutput?      livePreview; // TODO this should be a list as well; even though comfyui does not at this time, it would be reasonable to expect the server will support multiple runs in parallel at some point, or could be a router over multiple ComfyUI cores
    }

    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.workflow_output_history");

    private readonly Dictionary<OutputId, NodeOutput>     _outputs          = new();
    private readonly Dictionary<WorkflowId, WorkflowState> _workflows        = new();
    private readonly Dictionary<PromptId, PromptRun>       _promptToRun      = new();
    private readonly Dictionary<PromptId, WorkflowId>      _promptToWorkflow = new();
    private readonly List<OutputId>                        _globalOutputIds  = [];

    private int _nextOrdinal;

    // private OutputId? _selectedGlobalOutput;

    // Mutation counter for surface-layer cache keys (see
    // IOutputHistorySurface.Version). Incremented whenever the global
    // output list changes shape. Selection-only flips don't bump this.

    // private readonly Dictionary<WorkflowId, OutputId?> _lastSelectedOutputByWorkflow = new();
    // private readonly Dictionary<WorkflowId, string?>   _lastDisplaySignatureByWorkflow = new();
    // private readonly Dictionary<PromptId, string>      _lastPromptStatusByPrompt = new();
    // private readonly Dictionary<PromptId, NodeId?>     _lastPromptNodeByPrompt = new();
    // public readonly Func<string?> getActiveWorkflowId;

    // private readonly List<WorkflowState> _filtered        = [];
    // private          int               _filteredVersion = -1;
    // private          WorkflowId?      _filteredWorkflow;

    public int Version { get; private set; }

    public WorkflowState? this[WorkflowId? workflow]
    {
        get => workflow is not { } workflowId ? null : _workflows.GetValueOrDefault(workflowId);
    }

    public WorkflowState? this[string? workflow] => this[WorkflowId.FromNullable(workflow)];

    // MANAGEMENT
    // ----------------------------------------

    public void ClearWorkflow(string workflow) => ClearWorkflow(WorkflowId.From(workflow));

    public void ClearWorkflow(WorkflowId workflow)
    {
        if (!_workflows.Remove(workflow, out WorkflowState? state)) return;
        _log.TraceEvent("history.workflow.cleared", workflow);

        NodeOutput? livePreview = state.livePreview;
        if (livePreview is not null)
        {
            _outputs.Remove(livePreview.output);
            Release(livePreview.texture);
        }
        foreach (NodeOutput entry in state.outputs)
            RemoveOutput(entry);

        foreach (KeyValuePair<PromptId, WorkflowId> kv in _promptToWorkflow.ToList())
        {
            if (kv.Value == workflow)
            {
                _promptToWorkflow.Remove(kv.Key);
                _promptToRun.Remove(kv.Key);
                // _lastPromptStatusByPrompt.Remove(kv.Key);
                // _lastPromptNodeByPrompt.Remove(kv.Key);
            }
        }
        // _lastSelectedOutputByWorkflow.Remove(workflow);
        // _lastDisplaySignatureByWorkflow.Remove(workflow);
        // SyncGlobalSelection();
    }

    public NodeOutput? RemoveOutput(string? output) => RemoveOutput(OutputId.FromNullable(output));

    public NodeOutput? RemoveOutput(OutputId? output)
    {
        NodeOutput? entry = GetOutput(output);
        if (entry is null) return null;
        WorkflowState? hist = this[entry.workflow];
        if (hist is not null)
        {
            hist.outputs = hist.outputs.Where(candidate => candidate.output != entry.output).ToList();
            // if (hist.SelectedOutput == entry.output)
            // hist.SelectedOutput = hist.outputs.Count > 0 ? hist.outputs[^1].output : null;
        }
        PromptRun? run = GetRun(entry.prompt);
        if (run is not null)
            run.outputs = run.outputs.Where(output => output != entry.output).ToList();
        _log.TraceEvent("history.entry.removed", entry.output);
        RemoveOutput(entry);
        // SyncGlobalSelection();
        // TraceSelectionChange(entry.workflow, "remove_entry");
        // TraceDisplayChange(entry.workflow, "remove_entry");
        return entry;
    }

    private void RemoveOutput(NodeOutput entry)
    {
        _outputs.Remove(entry.output);
        _globalOutputIds.Remove(entry.output);
        Release(entry.texture);
        Version++;
    }

    public NodeOutput AddOutput(
        string workflow,
        int width,
        int height,
        string filename,
        string prompt,
        string? outputNode = null,
        byte[]? imageBytes = null) =>
        AddOutput(
            WorkflowId.From(workflow),
            width,
            height,
            filename,
            PromptId.From(prompt),
            NodeId.FromNullable(outputNode),
            imageBytes);

    public NodeOutput AddOutput(
        WorkflowId workflow,
        int width,
        int height,
        string filename,
        PromptId prompt,
        NodeId? outputNode = null,
        byte[]? imageBytes = null)
    {
        WorkflowState state = EnsureHistory(workflow);
        NodeOutput entry = new()
        {
            workflow   = workflow,
            prompt     = prompt,
            node       = outputNode,
            ordinal    = _nextOrdinal++,
            width      = width,
            height     = height,
            filename   = filename,
            imageBytes = imageBytes
        };
        state.outputs.Add(entry);
        _outputs[entry.output] = entry;
        _globalOutputIds.Add(entry.output);
        Version++;

        if (!prompt.IsEmpty)
        {
            if (!_promptToRun.TryGetValue(prompt, out PromptRun? run))
            {
                run = new PromptRun
                {
                    prompt   = prompt,
                    workflow = workflow,
                    ordinal  = entry.ordinal
                };
                _promptToRun[prompt] = run;
            }
            run.outputs.Add(entry.output);
            run.lastOutputAt = entry.createdAt;
        }

        if (state.livePreview is not null)
        {
            _outputs.Remove(state.livePreview.output);
            Release(state.livePreview.texture);
        }

        state.livePreview = null;
        _log.TraceEvent("history.entry.added", $"workflow={workflow} output={entry.output}");
        // TraceSelectionChange(workflow, "add_output");
        // TraceDisplayChange(workflow, "add_output");
        return entry;
    }

    // public IReadOnlyList<NodeOutput> EntriesForWorkflow(string? workflow)
    // {
    //     WorkflowId? workflowId = WorkflowId.FromNullable(workflow);
    //     if (workflowId is null) return [];
    //     int version = Version;
    //     if (version == _filteredVersion && workflowId == _filteredWorkflow)
    //         return _filtered;
    //
    //     _filtered.Clear();
    //     WorkflowState? state = this[workflow];
    //     if (state is null)
    //         return []; // TODO this probably isnt optimized into a singleton and allocates every time
    //
    //     foreach (NodeOutput entry in state.outputs)
    //     {
    //         if (entry.workflow == workflowId)
    //             _filtered.Add(entry);
    //     }
    //
    //     _filteredVersion    = version;
    //     _filteredWorkflow   = workflowId;
    //     return _filtered;
    // }

    public WorkflowState EnsureHistory(string workflow) => EnsureHistory(WorkflowId.From(workflow));

    public WorkflowState EnsureHistory(WorkflowId workflow)
    {
        if (!_workflows.TryGetValue(workflow, out WorkflowState? state))
        {
            state = new WorkflowState
            {
                workflow = workflow,
            };
            _workflows[workflow] = state;
        }
        return state;
    }


    // SIGNALS
    // ----------------------------------------

    public void AddPrompt(string prompt, string workflow, int? queueNumber = null) =>
        AddPrompt(PromptId.From(prompt), WorkflowId.From(workflow), queueNumber);

    public void AddPrompt(PromptId prompt, WorkflowId workflow, int? queueNumber = null)
    {
        if (prompt.IsEmpty || workflow.IsEmpty) return;
        _promptToWorkflow[prompt] = workflow;
        _promptToRun[prompt] = new PromptRun
        {
            prompt      = prompt,
            workflow    = workflow,
            ordinal     = _nextOrdinal++,
            queueNumber = queueNumber
        };
    }

    public PromptRun? GetRun(string? prompt)
    {
        return PromptId.FromNullable(prompt) is not { } promptId
            ? null
            : _promptToRun.GetValueOrDefault(promptId);
    }

    public PromptRun? GetRun(PromptId? prompt)
    {
        return prompt is not { } promptId ? null : _promptToRun.GetValueOrDefault(promptId);
    }

    public List<PromptRun> GetRuns(string? workflow = null, ISet<string>? statuses = null) =>
        GetRuns(WorkflowId.FromNullable(workflow), statuses);

    public List<PromptRun> GetRuns(WorkflowId? workflow, ISet<string>? statuses = null)
    {
        IEnumerable<PromptRun> runs = _promptToRun.Values;
        if (workflow is { } workflowId)
            runs = runs.Where(run => run.workflow == workflowId);
        if (statuses is not null)
            runs = runs.Where(run => statuses.Contains(run.status));
        return runs
            .OrderByDescending(r => r.finishedAt ?? r.lastOutputAt ?? r.startedAt ?? r.queuedAt)
            .ToList();
    }

    public WorkflowId? GetWorkflowByPrompt(string? prompt) =>
        GetWorkflowByPrompt(PromptId.FromNullable(prompt));

    public WorkflowId? GetWorkflowByPrompt(PromptId? prompt)
    {
        if (prompt is not { } promptId) return null;
        return _promptToWorkflow.TryGetValue(promptId, out WorkflowId workflow)
            ? workflow
            : null;
    }

    // public void ClearLivePreviewForPrompt(string? prompt)
    // {
    //     WorkflowId? workflow = GetWorkflowByPrompt(prompt);
    //     if (workflow is null) return;
    //     ClearLivePreview(workflow);
    // }

    // public void ClearLivePreview(string? workflow)
    // {
    //     WorkflowState? state = this[workflow];
    //     if (state is null || state.livePreview is null) return;
    //     WorkflowId workflowId = state.workflow;
    //     _outputs.Remove(state.livePreview.output);
    //     Release(state.livePreview.texture);
    //     state.livePreview = null;
    //     _log.TraceEvent("history.live_preview.cleared", workflowId);
    //     // TraceDisplayChange(workflowId, "clear_live_preview");
    // }

    // public NodeOutput SetLivePreview(
    //     string workflow,
    //     int texture,
    //     int width,
    //     int height,
    //     string? prompt,
    //     string? node = null,
    //     byte[]? imageBytes = null)
    // {
    //     WorkflowState state = EnsureHistory(workflow);
    //     TextureId textureId = TextureId.From(texture);
    //     if (state.livePreview is not null && state.livePreview.texture != textureId)
    //     {
    //         _outputs.Remove(state.livePreview.output);
    //         Release(state.livePreview.texture);
    //     }
    //     NodeOutput entry = new()
    //     {
    //         workflow   = WorkflowId.From(workflow),
    //         prompt     = PromptId.FromNullable(prompt),
    //         node       = NodeId.FromNullable(node),
    //         ordinal    = _nextOrdinal++,
    //         texture    = textureId,
    //         width      = width,
    //         height     = height,
    //         filename   = "preview.jpg",
    //         imageBytes = imageBytes
    //     };
    //     state.livePreview  = entry;
    //     _outputs[entry.output] = entry;
    //     PromptRun? run = GetRun(entry.prompt);
    //     if (run is not null) run.lastPreviewAt = entry.createdAt;
    //     _log.TraceEvent("history.live_preview.set", workflow);
    //     // TraceDisplayChange(entry.workflow, "set_live_preview");
    //     return entry;
    // }


    // private List<NodeOutput> OrderedEntries(string? workflow = null)
    // {
    //     List<NodeOutput> entries;
    //     if (!string.IsNullOrEmpty(workflow))
    //     {
    //         entries = [..EntriesForWorkflow(workflow)];
    //     } else
    //     {
    //         entries = [];
    //         foreach (OutputId output in _globalOutputIds)
    //             if (_outputs.TryGetValue(output, out NodeOutput? entry))
    //                 entries.Add(entry);
    //     }
    //     entries.Sort((a, b) => b.ordinal.CompareTo(a.ordinal));
    //     return entries;
    // }

    public IReadOnlyList<NodeOutput> EntriesForWorkflow(string? workflow) =>
        EntriesForWorkflow(WorkflowId.FromNullable(workflow));

    public IReadOnlyList<NodeOutput> EntriesForWorkflow(WorkflowId? workflow)
    {
        WorkflowState? state = this[workflow];
        return state?.outputs ?? [];
    }

    public NodeOutput? DisplayEntry(string? workflow) =>
        DisplayEntry(WorkflowId.FromNullable(workflow));

    public NodeOutput? DisplayEntry(WorkflowId? workflow)
    {
        WorkflowState? state = this[workflow];
        if (state is null) return null;
        return state.livePreview ?? (state.outputs.Count > 0 ? state.outputs[^1] : null);
    }

    public NodeOutput? GetLatestOutput(string workflow, string node) =>
        GetLatestOutput(WorkflowId.From(workflow), NodeId.From(node));

    public NodeOutput? GetLatestOutput(WorkflowId workflow, NodeId node)
    {
        IReadOnlyList<NodeOutput> entries = EntriesForWorkflow(workflow);
        for (int i = entries.Count - 1; i >= 0; i--)
            if (entries[i].node == node)
                return entries[i];
        return null;
    }

    public List<NodeOutput> RemoveEntriesForPrompt(string prompt) =>
        RemoveEntriesForPrompt(PromptId.From(prompt));

    public List<NodeOutput> RemoveEntriesForPrompt(PromptId prompt)
    {
        List<NodeOutput> rem = _outputs.Values.Where(e => e.prompt == prompt).ToList();
        foreach (NodeOutput entry in rem)
            RemoveOutput(entry.output);
        return rem;
    }

    public NodeOutput? GetOutput(string? output) => GetOutput(OutputId.FromNullable(output));

    public NodeOutput? GetOutput(OutputId? output)
    {
        return output is not { } outputId ? null : _outputs.GetValueOrDefault(outputId);
    }

    private static void Release(TextureId texture)
    {
        // Texture custody is still being hoisted out of the old Python-shaped
        // history actor. Keep the typed call site so the release hook can land
        // behind one small boundary instead of leaking raw ints again.
        _ = texture;
    }


    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    // TRACING
    // ----------------------------------------

    // private string? DisplaySignature(string workflow)
    // {
    //     WorkflowState? state = this[workflow];
    //     if (state is null) return null;
    //     if (state.livePreview is not null) return $"preview:{state.livePreview.output}";
    //     NodeOutput? selected = DisplayEntry(workflow);
    //     return selected is null ? null : $"output:{selected.output}";
    // }

    // private void TraceSelectionChange(WorkflowId workflow, string reason)
    // {
    //     WorkflowState? state = this[workflow];
    //     if (state is null) return;
    //     OutputId? selected = DisplayEntry(workflow)?.output;
    //     _lastSelectedOutputByWorkflow.TryGetValue(workflow, out OutputId? prev);
    //     if (prev == selected) return;
    //     _log.TraceTransition(
    //         "history.selection",
    //         prev?.ToString() ?? "<none>",
    //         selected?.ToString() ?? "<none>");
    //     _lastSelectedOutputByWorkflow[workflow] = selected;
    // }

    // private void TraceDisplayChange(WorkflowId workflow, string reason)
    // {
    //     WorkflowState? state = this[workflow];
    //     if (state is null) return;
    //     string? signature = DisplaySignature(workflow);
    //     _lastDisplaySignatureByWorkflow.TryGetValue(workflow, out string? prev);
    //     if (prev == signature) return;
    //     _log.TraceTransition(
    //         "history.display",
    //         prev ?? "<none>",
    //         signature ?? "<none>");
    //     _lastDisplaySignatureByWorkflow[workflow] = signature;
    // }

    // private void TracePromptRun(string? prompt, string reason)
    // {
    //     PromptId? promptId = PromptId.FromNullable(prompt);
    //     if (promptId is null) return;
    //     PromptRun? run = GetRun(promptId);
    //     if (run is null) return;
    //     _lastPromptStatusByPrompt.TryGetValue(promptId, out string? prevStatus);
    //     _lastPromptNodeByPrompt.TryGetValue(promptId, out NodeId? prevNode);
    //     if (prevStatus == run.status && prevNode == run.activeNode) return;
    //     _log.TraceTransition(
    //         "history.prompt.run",
    //         prevStatus ?? "<none>",
    //         run.status);
    //     _lastPromptStatusByPrompt[promptId] = run.status;
    //     _lastPromptNodeByPrompt[promptId]   = run.activeNode;
    // }
}
