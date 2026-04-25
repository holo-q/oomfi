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
        public required string WorkflowID { get; init; }

        // Runtime slots. Not persisted (WorkflowOutputHistory mutates these
        // in place as live previews and final outputs stream in), not in the
        // JSON source-gen context, so fields per project convention.
        public List<NodeOutput> outputs = [];
        public NodeOutput?      livePreview; // TODO this should be a list as well; even though comfyui does not at this time, it would be reasonable to expect the server will support multiple runs in parallel at some point, or could be a router over multiple ComfyUI cores
    }

    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.workflow_output_history");

    private readonly Dictionary<string, NodeOutput>    _outputs         = new();
    private readonly Dictionary<string, WorkflowState> _workflows       = new();
    private readonly List<string>                      _globalOutputIds = [];

    private int _nextOrdinal;

    // private string? _selectedGlobalOutputId;

    // Mutation counter for surface-layer cache keys (see
    // IOutputHistorySurface.Version). Incremented whenever the global
    // output list changes shape. Selection-only flips don't bump this.

    // private readonly Dictionary<string, string?> _lastSelectedOutputByWorkflow   = new();
    // private readonly Dictionary<string, string?> _lastDisplaySignatureByWorkflow = new();
    // private readonly Dictionary<string, string>  _lastPromptStatusByPrompt       = new();
    // private readonly Dictionary<string, string?> _lastPromptNodeByPrompt         = new();
    // public readonly Func<string?> getActiveWorkflowId;

    // private readonly List<WorkflowState> _filtered        = [];
    // private          int               _filteredVersion = -1;
    // private          string?           _filteredWorkflowId;

    public int Version { get; private set; }

    public WorkflowState? this[string? wid]
    {
        get
        {
            if (string.IsNullOrEmpty(wid)) return null;
            return _workflows.GetValueOrDefault(wid);
        }
    }

    // MANAGEMENT
    // ----------------------------------------

    public void ClearWorkflow(string wid)
    {
        if (!_workflows.Remove(wid, out WorkflowState? state)) return;
        _log.TraceEvent("history.workflow.cleared", wid);

        NodeOutput? livePreview = state.livePreview;
        if (livePreview is not null)
        {
            _outputs.Remove(livePreview.id);
            Release(livePreview.textureID);
        }
        foreach (NodeOutput entry in state.outputs)
            RemoveOutput(entry);

        foreach (KeyValuePair<string, string> kv in _promptToWorkflow.ToList())
        {
            if (kv.Value == wid)
            {
                _promptToWorkflow.Remove(kv.Key);
                _promptToRun.Remove(kv.Key);
                // _lastPromptStatusByPrompt.Remove(kv.Key);
                // _lastPromptNodeByPrompt.Remove(kv.Key);
            }
        }
        // _lastSelectedOutputByWorkflow.Remove(wid);
        // _lastDisplaySignatureByWorkflow.Remove(wid);
        // SyncGlobalSelection();
    }

    public NodeOutput? RemoveOutput(string? eid)
    {
        NodeOutput? entry = GetOutput(eid);
        if (entry is null) return null;
        WorkflowState? hist = this[entry.workflowID];
        if (hist is not null)
        {
            hist.outputs = hist.outputs.Where(candidate => candidate.id != entry.id).ToList();
            // if (hist.SelectedOutputId == entry.ID)
            // hist.SelectedOutputId = hist.outputs.Count > 0 ? hist.outputs[^1].ID : null;
        }
        PromptRun? run = GetRun(entry.promptID);
        if (run is not null)
            run.outputIds = run.outputIds.Where(id => id != entry.id).ToList();
        _log.TraceEvent("history.entry.removed", entry.id);
        RemoveOutput(entry);
        // SyncGlobalSelection();
        // TraceSelectionChange(entry.WorkflowId, "remove_entry");
        // TraceDisplayChange(entry.WorkflowId, "remove_entry");
        return entry;
    }

    private void RemoveOutput(NodeOutput entry)
    {
        _outputs.Remove(entry.id);
        _globalOutputIds.Remove(entry.id);
        Release(entry.textureID);
        Version++;
    }

    public NodeOutput AddOutput(
        string wid,
        int width,
        int height,
        string filename,
        string ppid,
        string? nidOutput = null,
        byte[]? imageBytes = null)
    {
        WorkflowState state = EnsureHistory(wid);
        NodeOutput entry = new()
        {
            workflowID = wid,
            promptID   = ppid,
            nodeID     = nidOutput,
            ordinal    = _nextOrdinal++,
            width      = width,
            height     = height,
            filename   = filename,
            imageBytes = imageBytes
        };
        state.outputs.Add(entry);
        _outputs[entry.id] = entry;
        _globalOutputIds.Add(entry.id);
        Version++;

        if (!string.IsNullOrEmpty(ppid))
        {
            if (!_promptToRun.TryGetValue(ppid, out PromptRun? run))
            {
                run = new PromptRun
                {
                    id      = ppid,
                    wid     = wid,
                    ordinal = entry.ordinal
                };
                _promptToRun[ppid] = run;
            }
            run.outputIds.Add(entry.id);
            run.lastOutputAt = entry.createdAt;
        }

        if (state.livePreview is not null)
        {
            _outputs.Remove(state.livePreview.id);
            Release(state.livePreview.textureID);
        }

        state.livePreview = null;
        _log.TraceEvent("history.entry.added", $"wf={wid} id={entry.id}");
        // TraceSelectionChange(wid, "add_output");
        // TraceDisplayChange(wid, "add_output");
        return entry;
    }

    // public IReadOnlyList<WorkflowState> GetEntriesForWorkflow(string? wid)
    // {
    //     if (string.IsNullOrEmpty(wid)) return [];
    //     int version = Version;
    //     if (version == _filteredVersion && wid == _filteredWorkflowId)
    //         return _filtered;
    //
    //     _filtered.Clear();
    //     WorkflowHistory? hist = this[wid];
    //     if (hist == null)
    //         return []; // TODO this probably isnt optimized into a singleton and allocates every time
    //
    //     foreach (WorkflowState entry in hist.outputs)
    //     {
    //         if (entry.WorkflowID == wid)
    //             _filtered.Add(entry);
    //     }
    //
    //     _filteredVersion    = version;
    //     _filteredWorkflowId = wid;
    //     return _filtered;
    // }

    public WorkflowState EnsureHistory(string wid)
    {
        if (!_workflows.TryGetValue(wid, out WorkflowState? state))
        {
            state = new WorkflowState
            {
                WorkflowID = wid,
            };
            _workflows[wid] = state;
        }
        return state;
    }


    // SIGNALS
    // ----------------------------------------

    public string? GetWorkflowByPrompt(string? ppid)
    {
        if (string.IsNullOrEmpty(ppid)) return null;
        return _promptToWorkflow.GetValueOrDefault(ppid);
    }

    // public void ClearLivePreviewForPrompt(string? ppid)
    // {
    //     string? wid = GetWorkflowByPrompt(ppid);
    //     if (wid is null) return;
    //     ClearLivePreview(wid);
    // }

    // public void ClearLivePreview(string? wid)
    // {
    //     WorkflowHistory? state = this[wid];
    //     if (state is null || state.livePreview is null) return;
    //     string workflowKey = state.WorkflowID;
    //     _outputs.Remove(state.livePreview.ID);
    //     Release(state.livePreview.TextureID);
    //     state.livePreview = null;
    //     _log.TraceEvent("history.live_preview.cleared", workflowKey);
    //     // TraceDisplayChange(workflowKey, "clear_live_preview");
    // }

    // public WorkflowState SetLivePreview(
    //     string wid,
    //     int texid,
    //     int width,
    //     int height,
    //     string? ppid,
    //     string? nid = null,
    //     byte[]? imageBytes = null)
    // {
    //     WorkflowHistory state = EnsureHistory(wid);
    //     if (state.livePreview is not null && state.livePreview.TextureID != texid)
    //     {
    //         _outputs.Remove(state.livePreview.ID);
    //         Release(state.livePreview.TextureID);
    //     }
    //     WorkflowState entry = new()
    //     {
    //         WorkflowID = wid,
    //         PromptID   = ppid,
    //         NodeId     = nid,
    //         Ordinal    = _nextIndex++,
    //         TextureID  = texid,
    //         Width      = width,
    //         Height     = height,
    //         Filename   = "preview.jpg",
    //         ImageBytes = imageBytes
    //     };
    //     state.livePreview  = entry;
    //     _outputs[entry.ID] = entry;
    //     PromptRun? run                         = GetRun(entry.PromptID);
    //     if (run is not null) run.LastPreviewAt = entry.CreatedAt;
    //     _log.TraceEvent("history.live_preview.set", wid);
    //     // TraceDisplayChange(wid, "set_live_preview");
    //     return entry;
    // }


    // private List<WorkflowState> GetOrderedEntries(string? wid = null)
    // {
    //     List<WorkflowState> entries;
    //     if (!string.IsNullOrEmpty(wid))
    //     {
    //         entries = [..GetEntriesForWorkflow(wid)];
    //     } else
    //     {
    //         entries = [];
    //         foreach (string id in _globalOutputIds)
    //             if (_outputs.TryGetValue(id, out WorkflowState? entry))
    //                 entries.Add(entry);
    //     }
    //     entries.Sort((a, b) => b.Ordinal.CompareTo(a.Ordinal));
    //     return entries;
    // }

    public WorkflowState? GetLatestOutput(string wid, string nid)
    {
        List<WorkflowState> entries = GetHistoryEntries(wid);
        for (int i = entries.Count - 1; i >= 0; i--)
            if (entries[i].NodeId == nid)
                return entries[i];
        return null;
    }

    public List<NodeOutput> RemoveEntriesForPrompt(string ppid)
    {
        List<NodeOutput> rem = _outputs.Values.Where(e => e.promptID == ppid).ToList();
        foreach (NodeOutput entry in rem)
            RemoveOutput(entry.id);
        return rem;
    }

    public NodeOutput? GetOutput(string outputId)
    {
        return _outputs.GetValueOrDefault(outputId);
    }


    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    // TRACING
    // ----------------------------------------

    // private string? DisplaySignature(string wid)
    // {
    //     WorkflowHistory? state = GetHistory(wid);
    //     if (state is null) return null;
    //     if (state.livePreview is not null) return $"preview:{state.livePreview.ID}";
    //     WorkflowState? selected = SelectedOutput(wid);
    //     if (selected is null) return null;
    //     return $"output:{selected.ID}";
    // }

    // private void TraceSelectionChange(string wid, string reason)
    // {
    //     WorkflowHistory? state = GetWorkflowState(wid);
    //     if (state is null) return;
    //     string? selected = state.SelectedOutputId;
    //     _lastSelectedOutputByWorkflow.TryGetValue(wid, out string? prev);
    //     if (prev == selected) return;
    //     _log.TraceTransition(
    //         "history.selection",
    //         prev ?? "<none>",
    //         selected ?? "<none>");
    //     _lastSelectedOutputByWorkflow[wid] = selected;
    // }

    // private void TraceDisplayChange(string wid, string reason)
    // {
    //     WorkflowHistory? state = GetWorkflowState(wid);
    //     if (state is null) return;
    //     string? signature = DisplaySignature(wid);
    //     _lastDisplaySignatureByWorkflow.TryGetValue(wid, out string? prev);
    //     if (prev == signature) return;
    //     _log.TraceTransition(
    //         "history.display",
    //         prev ?? "<none>",
    //         signature ?? "<none>");
    //     _lastDisplaySignatureByWorkflow[wid] = signature;
    // }

    // private void TracePromptRun(string? ppid, string reason)
    // {
    //     if (string.IsNullOrEmpty(ppid)) return;
    //     PromptRun? run = RunForPrompt(ppid);
    //     if (run is null) return;
    //     _lastPromptStatusByPrompt.TryGetValue(ppid, out string? prevStatus);
    //     _lastPromptNodeByPrompt.TryGetValue(ppid, out string? prevNode);
    //     if (prevStatus == run.Status && prevNode == run.ActiveNodeId) return;
    //     _log.TraceTransition(
    //         "history.prompt.run",
    //         prevStatus ?? "<none>",
    //         run.Status);
    //     _lastPromptStatusByPrompt[ppid] = run.Status;
    //     _lastPromptNodeByPrompt[ppid]   = run.ActiveNodeId;
    // }
}
