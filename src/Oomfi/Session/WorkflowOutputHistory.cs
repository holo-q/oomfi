namespace Oomfi;

/// <summary>
/// Shared output history keyed by workflow/tab id, plus a global index.
///
/// <para>
/// The old preview path let PreviewWindow own both the model and the view:
/// live preview texture, completed outputs, selection, and thumbnail
/// strip. Bench and history-strip Gallery need that same truth, so the
/// state now lives here at the app layer and windows become consumers
/// instead of hoarders.
/// </para>
///
/// <para>Preview, Bench, and Gallery already consume workflow-local state.
/// The next parity step is a global-first history surface without
/// breaking those callers, so this class owns both layers:</para>
/// <list type="bullet">
///   <item>workflow-local display state for the active tab</item>
///   <item>app-wide output/run indexing for history queries and
///     navigation</item>
/// </list>
///
/// Direct port of Python <c>oomfi.session.workflow_output_history.WorkflowOutputHistory</c>.
/// </summary>
public sealed class WorkflowOutputHistory : IWorkflowOutputHistory, IOutputHistorySurface
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.workflow_output_history");

    private readonly Dictionary<string, WorkflowOutputState> _states           = new();
    private readonly Dictionary<string, string>              _promptToWorkflow = new();
    private readonly Dictionary<string, PromptRun>           _runsByPrompt     = new();
    private readonly Dictionary<string, OutputEntry>         _entriesById      = new();
    private readonly List<string>                            _globalOutputIds  = [];
    private          string?                                 _selectedGlobalOutputId;
    // Mutation counter for surface-layer cache keys (see
    // IOutputHistorySurface.Version). Incremented whenever the global
    // output list changes shape. Selection-only flips don't bump this.
    private          int                                     _version;
    private readonly int                                     _maxOutputs;
    private readonly Action<int>?                            _releaseTexture;
    private          int                                     _ordinal;
    private readonly Dictionary<string, string?>             _lastSelectedOutputByWorkflow   = new();
    private readonly Dictionary<string, string?>             _lastDisplaySignatureByWorkflow = new();
    private readonly Dictionary<string, string>              _lastPromptStatusByPrompt       = new();
    private readonly Dictionary<string, string?>             _lastPromptNodeByPrompt         = new();

    public WorkflowOutputHistory(int maxOutputs = 100, Action<int>? releaseTexture = null)
    {
        _maxOutputs     = Math.Max(1, maxOutputs);
        _releaseTexture = releaseTexture;
    }

    public IReadOnlyList<Oomfi.Platform.OutputEntry> Entries =>
        GetHistoryEntries().Select(ToSurfaceEntry).ToList();

    public int Version => _version;

    public Oomfi.Platform.OutputEntry? Selected
    {
        get
        {
            OutputEntry? entry = GetSelectedHistoryEntry();
            return entry is null ? null : ToSurfaceEntry(entry);
        }
    }

    public string? ActiveNodeForPrompt(string? promptId) =>
        RunForPrompt(promptId)?.ActiveNodeId;

    public void Select(Oomfi.Platform.OutputEntry entry) =>
        SelectHistoryEntry(entry.ID);

    public void Reveal(Oomfi.Platform.OutputEntry entry) =>
        SelectHistoryEntry(entry.ID);

    public void RecordLivePreview(
        string workflowId,
        int textureId,
        int width,
        int height,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null) =>
        SetLivePreview(workflowId, textureId, width, height, promptId, nodeId, imageBytes);

    public void RecordOutput(
        string workflowId,
        int textureId,
        int width,
        int height,
        string filename,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null) =>
        AddOutput(workflowId, textureId, width, height, filename, promptId, nodeId, imageBytes);

    private int NextOrdinal() => ++_ordinal;

    private string? DisplaySignature(string workflowId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return null;
        if (state.livePreview is not null) return $"preview:{state.livePreview.ID}";
        OutputEntry? selected = SelectedOutput(workflowId);
        if (selected is null) return null;
        return $"output:{selected.ID}";
    }

    private void TraceSelectionChange(string workflowId, string reason)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return;
        string? selected = state.SelectedOutputId;
        _lastSelectedOutputByWorkflow.TryGetValue(workflowId, out string? prev);
        if (prev == selected) return;
        _log.TraceTransition(
            "history.selection",
            prev ?? "<none>",
            selected ?? "<none>");
        _lastSelectedOutputByWorkflow[workflowId] = selected;
    }

    private void TraceDisplayChange(string workflowId, string reason)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return;
        string? signature = DisplaySignature(workflowId);
        _lastDisplaySignatureByWorkflow.TryGetValue(workflowId, out string? prev);
        if (prev == signature) return;
        _log.TraceTransition(
            "history.display",
            prev ?? "<none>",
            signature ?? "<none>");
        _lastDisplaySignatureByWorkflow[workflowId] = signature;
    }

    private void TracePromptRun(string? promptId, string reason)
    {
        if (string.IsNullOrEmpty(promptId)) return;
        PromptRun? run = RunForPrompt(promptId);
        if (run is null) return;
        _lastPromptStatusByPrompt.TryGetValue(promptId, out string? prevStatus);
        _lastPromptNodeByPrompt.TryGetValue(promptId, out string? prevNode);
        if (prevStatus == run.Status && prevNode == run.ActiveNodeId) return;
        _log.TraceTransition(
            "history.prompt.run",
            prevStatus ?? "<none>",
            run.Status);
        _lastPromptStatusByPrompt[promptId] = run.Status;
        _lastPromptNodeByPrompt[promptId]   = run.ActiveNodeId;
    }

    public WorkflowOutputState? GetWorkflowState(string? workflowId)
    {
        if (string.IsNullOrEmpty(workflowId)) return null;
        return _states.GetValueOrDefault(workflowId);
    }

    public WorkflowOutputState EnsureWorkflow(string workflowId, string? workflowLabel = null)
    {
        if (!_states.TryGetValue(workflowId, out WorkflowOutputState? state))
        {
            state = new WorkflowOutputState
            {
                WorkflowId    = workflowId,
                WorkflowLabel = workflowLabel ?? string.Empty
            };
            _states[workflowId] = state;
        }
        else if (!string.IsNullOrEmpty(workflowLabel))
        {
            state.WorkflowLabel = workflowLabel;
        }
        return state;
    }

    public void SetWorkflowLabel(string workflowId, string? workflowLabel)
    {
        WorkflowOutputState state = EnsureWorkflow(workflowId, workflowLabel);
        string                 label = workflowLabel ?? string.Empty;
        state.WorkflowLabel = label;
        foreach (PromptRun run in _runsByPrompt.Values)
            if (run.WorkflowId == workflowId)
                run.WorkflowLabel = label;
    }

    public void BindPrompt(
        string promptId,
        string workflowId,
        string? workflowLabel = null,
        int? queueNumber = null)
    {
        if (string.IsNullOrEmpty(promptId) || string.IsNullOrEmpty(workflowId)) return;
        _promptToWorkflow[promptId] = workflowId;
        WorkflowOutputState state = EnsureWorkflow(workflowId, workflowLabel);
        state.ActivePromptId = promptId;
        _runsByPrompt[promptId] = new PromptRun
        {
            PromptId      = promptId,
            WorkflowId    = workflowId,
            Ordinal       = NextOrdinal(),
            WorkflowLabel = state.WorkflowLabel,
            QueueNumber   = queueNumber
        };
        _log.TraceEvent("history.prompt.bind", $"prompt_id={promptId} wf={workflowId}");
        TracePromptRun(promptId, "bind_prompt");
    }

    public void MarkPromptStarted(string? promptId, string? nodeId = null)
    {
        PromptRun? run = RunForPrompt(promptId);
        if (run is null) return;
        run.Status       =   "running";
        run.ActiveNodeId =   nodeId;
        run.StartedAt    ??= UnixNow();
        TracePromptRun(promptId, "mark_prompt_started");
    }

    public void MarkPromptNode(string? promptId, string? nodeId = null)
    {
        PromptRun? run = RunForPrompt(promptId);
        if (run is null) return;
        run.ActiveNodeId = nodeId;
        TracePromptRun(promptId, "mark_prompt_node");
    }

    public void MarkPromptFinished(string? promptId, string status, string? errorMessage = null)
    {
        PromptRun? run = RunForPrompt(promptId);
        if (run is null) return;
        run.Status       = status;
        run.ErrorMessage = errorMessage;
        run.FinishedAt   = UnixNow();
        run.ActiveNodeId = null;
        TracePromptRun(promptId, "mark_prompt_finished");
    }

    public string? WorkflowForPrompt(string? promptId)
    {
        if (string.IsNullOrEmpty(promptId)) return null;
        return _promptToWorkflow.GetValueOrDefault(promptId);
    }

    public void ClearWorkflow(string workflowId)
    {
        if (!_states.Remove(workflowId, out WorkflowOutputState? state)) return;
        _log.TraceEvent("history.workflow.cleared", workflowId);

        OutputEntry? livePreview = state.livePreview;
        if (livePreview is not null)
        {
            _entriesById.Remove(livePreview.ID);
            Release(livePreview.TextureId);
        }
        foreach (OutputEntry entry in state.outputs) DropOutputEntry(entry);

        foreach (KeyValuePair<string, string> kv in _promptToWorkflow.ToList())
        {
            if (kv.Value == workflowId)
            {
                _promptToWorkflow.Remove(kv.Key);
                _runsByPrompt.Remove(kv.Key);
                _lastPromptStatusByPrompt.Remove(kv.Key);
                _lastPromptNodeByPrompt.Remove(kv.Key);
            }
        }
        _lastSelectedOutputByWorkflow.Remove(workflowId);
        _lastDisplaySignatureByWorkflow.Remove(workflowId);
        SyncGlobalSelection();
    }

    public void ClearLivePreviewForPrompt(string? promptId)
    {
        string? workflowId = WorkflowForPrompt(promptId);
        if (workflowId is null) return;
        ClearLivePreview(workflowId);
    }

    public void ClearLivePreview(string? workflowId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null || state.livePreview is null) return;
        string workflowKey = state.WorkflowId;
        _entriesById.Remove(state.livePreview.ID);
        Release(state.livePreview.TextureId);
        state.livePreview = null;
        _log.TraceEvent("history.live_preview.cleared", workflowKey);
        TraceDisplayChange(workflowKey, "clear_live_preview");
    }

    public OutputEntry SetLivePreview(
        string workflowId,
        int textureId,
        int width,
        int height,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null)
    {
        WorkflowOutputState state = EnsureWorkflow(workflowId);
        if (state.livePreview is not null && state.livePreview.TextureId != textureId)
        {
            _entriesById.Remove(state.livePreview.ID);
            Release(state.livePreview.TextureId);
        }
        OutputEntry entry = new()
        {
            WorkflowId = workflowId,
            PromptId   = promptId ?? state.ActivePromptId,
            NodeId     = nodeId,
            Ordinal    = NextOrdinal(),
            TextureId  = textureId,
            Width      = width,
            Height     = height,
            Filename   = "preview.jpg",
            ImageBytes = imageBytes
        };
        state.livePreview      = entry;
        _entriesById[entry.ID] = entry;
        PromptRun? run                         = RunForPrompt(entry.PromptId);
        if (run is not null) run.LastPreviewAt = entry.CreatedAt;
        _log.TraceEvent("history.live_preview.set", workflowId);
        TraceDisplayChange(workflowId, "set_live_preview");
        return entry;
    }

    public OutputEntry AddOutput(
        string workflowId,
        int textureId,
        int width,
        int height,
        string filename,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null)
    {
        WorkflowOutputState state            = EnsureWorkflow(workflowId);
        string?             resolvedPromptId = promptId ?? state.ActivePromptId;
        OutputEntry entry = new()
        {
            WorkflowId = workflowId,
            PromptId   = resolvedPromptId,
            NodeId     = nodeId,
            Ordinal    = NextOrdinal(),
            TextureId  = textureId,
            Width      = width,
            Height     = height,
            Filename   = filename,
            ImageBytes = imageBytes
        };
        state.outputs.Add(entry);
        _entriesById[entry.ID] = entry;
        _globalOutputIds.Add(entry.ID);
        _version++;
        if (!string.IsNullOrEmpty(resolvedPromptId))
        {
            if (!_runsByPrompt.TryGetValue(resolvedPromptId, out PromptRun? run))
            {
                run = new PromptRun
                {
                    PromptId      = resolvedPromptId,
                    WorkflowId    = workflowId,
                    Ordinal       = entry.Ordinal,
                    WorkflowLabel = state.WorkflowLabel
                };
                _runsByPrompt[resolvedPromptId] = run;
            }
            run.outputIds.Add(entry.ID);
            run.LastOutputAt = entry.CreatedAt;
        }
        if (state.outputs.Count > _maxOutputs)
        {
            OutputEntry evicted = state.outputs[0];
            state.outputs.RemoveAt(0);
            if (state.SelectedOutputId == evicted.ID) state.SelectedOutputId = null;
            DropOutputEntry(evicted);
        }
        state.SelectedOutputId  = entry.ID;
        _selectedGlobalOutputId = entry.ID;
        if (state.livePreview is not null)
        {
            _entriesById.Remove(state.livePreview.ID);
            Release(state.livePreview.TextureId);
        }
        state.livePreview = null;
        _log.TraceEvent("history.entry.added", $"wf={workflowId} id={entry.ID}");
        TraceSelectionChange(workflowId, "add_output");
        TraceDisplayChange(workflowId, "add_output");
        return entry;
    }

    public OutputEntry? SelectedOutput(string? workflowId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return null;
        if (!string.IsNullOrEmpty(state.SelectedOutputId))
        {
            foreach (OutputEntry entry in state.outputs)
                if (entry.ID == state.SelectedOutputId)
                    return entry;
        }
        return state.outputs.Count > 0 ? state.outputs[^1] : null;
    }

    public void SelectOutput(string? workflowId, string? outputId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return;
        string  workflowKey = state.WorkflowId;
        string? prev        = state.SelectedOutputId;
        if (outputId is null)
        {
            if (prev is null) return;
            state.SelectedOutputId = null;
            TraceSelectionChange(workflowKey, "select_output");
            TraceDisplayChange(workflowKey, "select_output");
            return;
        }
        if (state.outputs.Any(e => e.ID == outputId))
        {
            if (prev == outputId) return;
            state.SelectedOutputId  = outputId;
            _selectedGlobalOutputId = outputId;
            TraceSelectionChange(workflowKey, "select_output");
            TraceDisplayChange(workflowKey, "select_output");
        }
    }

    public List<OutputEntry> EntriesForWorkflow(string? workflowId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return [];
        return [..state.outputs];
    }

    public List<OutputEntry> GetHistoryEntries(string? workflowId = null)
    {
        List<OutputEntry> entries;
        if (!string.IsNullOrEmpty(workflowId))
        {
            entries = EntriesForWorkflow(workflowId);
        }
        else
        {
            entries = [];
            foreach (string id in _globalOutputIds)
                if (_entriesById.TryGetValue(id, out OutputEntry? e))
                    entries.Add(e);
        }
        entries.Sort((a, b) => b.Ordinal.CompareTo(a.Ordinal));
        return entries;
    }

    public OutputEntry? LatestOutputForNode(string? workflowId, string? nodeId)
    {
        if (string.IsNullOrEmpty(workflowId) || string.IsNullOrEmpty(nodeId)) return null;
        List<OutputEntry> entries = EntriesForWorkflow(workflowId);
        for (int i = entries.Count - 1; i >= 0; i--)
            if (entries[i].NodeId == nodeId)
                return entries[i];
        return null;
    }

    public OutputEntry? RemoveEntry(string? entryId)
    {
        OutputEntry? entry = GetEntryById(entryId);
        if (entry is null) return null;
        WorkflowOutputState? state = GetWorkflowState(entry.WorkflowId);
        if (state is not null)
        {
            state.outputs = state.outputs.Where(candidate => candidate.ID != entry.ID).ToList();
            if (state.SelectedOutputId == entry.ID)
                state.SelectedOutputId = state.outputs.Count > 0 ? state.outputs[^1].ID : null;
        }
        PromptRun? run = RunForPrompt(entry.PromptId);
        if (run is not null)
            run.outputIds = run.outputIds.Where(id => id != entry.ID).ToList();
        _log.TraceEvent("history.entry.removed", entry.ID);
        DropOutputEntry(entry);
        SyncGlobalSelection();
        TraceSelectionChange(entry.WorkflowId, "remove_entry");
        TraceDisplayChange(entry.WorkflowId, "remove_entry");
        return entry;
    }

    public List<OutputEntry> RemoveEntriesForPrompt(string? promptId)
    {
        if (string.IsNullOrEmpty(promptId)) return [];
        List<OutputEntry> doomed = _entriesById.Values.Where(e => e.PromptId == promptId).ToList();
        foreach (OutputEntry entry in doomed) RemoveEntry(entry.ID);
        return doomed;
    }

    public OutputEntry? GetEntryById(string? entryId)
    {
        if (string.IsNullOrEmpty(entryId)) return null;
        return _entriesById.GetValueOrDefault(entryId);
    }

    public PromptRun? RunForPrompt(string? promptId)
    {
        if (string.IsNullOrEmpty(promptId)) return null;
        return _runsByPrompt.GetValueOrDefault(promptId);
    }

    public List<PromptRun> Runs(string? workflowId = null, ISet<string>? statuses = null)
    {
        IEnumerable<PromptRun> runs = _runsByPrompt.Values;
        if (!string.IsNullOrEmpty(workflowId))
            runs = runs.Where(run => run.WorkflowId == workflowId);
        if (statuses is not null)
            runs = runs.Where(run => statuses.Contains(run.Status));
        return runs
            .OrderByDescending(r => r.FinishedAt ?? r.LastOutputAt ?? r.StartedAt ?? r.QueuedAt)
            .ToList();
    }

    public OutputEntry? GetSelectedHistoryEntry(string? workflowId = null)
    {
        if (!string.IsNullOrEmpty(workflowId)) return SelectedOutput(workflowId);
        OutputEntry? hit = GetEntryById(_selectedGlobalOutputId);
        if (hit is not null) return hit;
        if (_globalOutputIds.Count > 0) return GetEntryById(_globalOutputIds[^1]);
        return null;
    }

    public OutputEntry? SelectHistoryEntry(string? entryId)
    {
        OutputEntry? entry = GetEntryById(entryId);
        if (entry is null) return null;
        SelectOutput(entry.WorkflowId, entry.ID);
        _selectedGlobalOutputId = entry.ID;
        return entry;
    }

    public OutputEntry? SelectRelativeHistoryEntry(int step, string? workflowId = null)
    {
        List<OutputEntry> entries = GetHistoryEntries(workflowId);
        if (entries.Count == 0) return null;
        OutputEntry? current = GetSelectedHistoryEntry(workflowId);
        if (current is null) return SelectHistoryEntry(entries[0].ID);
        int index = entries.FindIndex(e => e.ID == current.ID);
        if (index < 0) return SelectHistoryEntry(entries[0].ID);
        OutputEntry target = entries[Math.Max(0, Math.Min(entries.Count - 1, index + step))];
        return SelectHistoryEntry(target.ID);
    }

    public OutputEntry? GetDisplayEntry(string? workflowId)
    {
        WorkflowOutputState? state = GetWorkflowState(workflowId);
        if (state is null) return null;
        if (state.livePreview is not null) return state.livePreview;
        return SelectedOutput(workflowId);
    }

    private void Release(int textureId)
    {
        if (_releaseTexture is null || textureId == 0) return;
        _releaseTexture(textureId);
    }

    private void DropOutputEntry(OutputEntry entry)
    {
        _entriesById.Remove(entry.ID);
        _globalOutputIds.Remove(entry.ID);
        Release(entry.TextureId);
        _version++;
    }

    private void SyncGlobalSelection()
    {
        if (_selectedGlobalOutputId is not null && _entriesById.ContainsKey(_selectedGlobalOutputId))
            return;
        _selectedGlobalOutputId = _globalOutputIds.Count > 0 ? _globalOutputIds[^1] : null;
    }

    private static Oomfi.Platform.OutputEntry ToSurfaceEntry(OutputEntry entry) => new(entry.ID, entry.WorkflowId, entry.NodeId, entry.PromptId, string.IsNullOrEmpty(entry.Filename) ? null : entry.Filename, DateTime.UnixEpoch.AddSeconds(entry.CreatedAt), string.IsNullOrEmpty(entry.Filename) ? [] : [entry.Filename], null, entry.Ordinal, entry.TextureId, entry.Width, entry.Height, entry.Filename, entry.CreatedAt);

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
