using System.Text.Json.Nodes;

using Oomfi.Platform;

using Vibekit.Platform.Storage;

namespace Oomfi;

public class OomfiWorkspace : Workspace<WorkflowTab>
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(OomfiWorkspace));

    private readonly PrefsRegistry _prefs;
    private readonly Notifier?     _notifier;

    private readonly Dictionary<PromptId, WorkflowTab> _promptToTab = new();
    private readonly Dictionary<OutputId, WorkflowTab> _outputToTab = new();
    private readonly List<OutputId>                    _globalOutputIds = [];

    private OutputId? _selectedGlobalOutput;

    private NodeCatalog? _nodeCatalog;

    public NodeCatalog? nodeCatalog
    {
        get => _nodeCatalog;
        set
        {
            _nodeCatalog = value;
            foreach (WorkflowTab tab in Tabs)
                tab.nodeCatalog = value;
        }
    }

    public event Action<OutputId>?   OutputRemoved;
    public event Action<PromptId>?   PromptRemoved;
    public event Action<WorkflowId>? WorkflowClosed;

    public OomfiWorkspace(PrefsRegistry prefs, Notifier? notifier)
    {
        _prefs    = prefs;
        _notifier = notifier;
    }

    protected override WorkflowTab MakeTab()
    {
        WorkflowTab tab = new(new WorkflowGraph())
        {
            notifier     = _notifier,
            saveWorkflow = SaveWorkflow,
            nodeCatalog  = nodeCatalog
        };
        return tab;
    }

    public new WorkflowTab AddTab(WorkflowTab tab)
    {
        tab.nodeCatalog = nodeCatalog;
        tab.graph.SetNodeProvider(tab);
        return base.AddTab(tab);
    }

    public void SaveWorkflow(WorkflowGraph graph, string path)
    {
        NodeCatalog catalog = nodeCatalog ?? new NodeCatalog();
        IReadOnlyDictionary<string, NodeDef> fallbacks = Tabs
            .FirstOrDefault(tab => ReferenceEquals(tab.graph, graph))
            ?.FallbackTypes
            ?? new Dictionary<string, NodeDef>(StringComparer.Ordinal);
        WorkflowIO.SaveWorkflow(graph, path, catalog, fallbacks);
    }

    protected override void OnActivated(WorkflowTab tab)
    {
        _log.TraceEvent("workspace.tab.activated", $"id={tab.ID} name={tab.Name}");
    }

    protected override void OnClosed(WorkflowTab tab)
    {
        WorkflowId workflow = WorkflowId.From(tab.ID);
        List<OutputId> outputs = tab.outputs.Select(entry => entry.output).ToList();
        foreach (OutputId output in outputs)
        {
            _outputToTab.Remove(output);
            _globalOutputIds.Remove(output);
            OutputRemoved?.Invoke(output);
        }

        foreach (PromptId prompt in _promptToTab
                     .Where(kv => ReferenceEquals(kv.Value, tab))
                     .Select(kv => kv.Key)
                     .ToList())
        {
            _promptToTab.Remove(prompt);
            PromptRemoved?.Invoke(prompt);
        }
        WorkflowClosed?.Invoke(workflow);

        if (_selectedGlobalOutput is { } selected && outputs.Contains(selected))
            _selectedGlobalOutput = null;
        base.OnClosed(tab);
        SyncGlobalSelection();
        _log.TraceEvent("workspace.tab.media_disposed", $"id={tab.ID} outputs={outputs.Count}");
    }

    /// <summary>Open the initial tab set once startup dependencies have settled.</summary>
    public void Bootstrap()
    {
        WorkflowTab tab = AddTab();
        Activate(tab.ID);
        _log.TraceEvent("workspace.session.bootstrap_blank", "tabs=1");
    }

    public PromptRun AddPrompt(PromptId prompt, WorkflowTab tab, int? queueNumber = null)
    {
        if (prompt.IsEmpty)
            throw new ArgumentException("Cannot add an empty prompt.", nameof(prompt));
        if (_promptToTab.TryGetValue(prompt, out WorkflowTab? existing))
        {
            _log.TraceWarn("workspace.prompt.add.duplicate", $"prompt={prompt} existing={existing.ID} requested={tab.ID}");
            return existing.GetRun(prompt) ?? existing.AddPrompt(prompt, queueNumber);
        }

        _promptToTab[prompt] = tab;
        PromptRun run = tab.AddPrompt(prompt, queueNumber);
        _log.TraceEvent("workspace.prompt.added", $"prompt={prompt} workflow={tab.ID}");
        return run;
    }

    public PromptRun? GetRun(string? prompt) => GetRun(PromptId.FromNullable(prompt));

    public PromptRun? GetRun(PromptId? prompt)
    {
        WorkflowTab? tab = TabForPrompt(prompt);
        return tab?.GetRun(prompt);
    }

    public List<PromptRun> GetRuns(string? workflow = null, ISet<string>? statuses = null) =>
        GetRuns(WorkflowId.FromNullable(workflow), statuses);

    public List<PromptRun> GetRuns(WorkflowId? workflow, ISet<string>? statuses = null)
    {
        IEnumerable<WorkflowTab> source;
        if (workflow is { } workflowId)
        {
            WorkflowTab? tab = this[workflowId];
            source = tab is null ? [] : [tab];
        } else
        {
            source = Tabs;
        }
        IEnumerable<PromptRun> runs = source.SelectMany(tab => tab.runs.Values);
        if (statuses is not null)
            runs = runs.Where(run => statuses.Contains(run.status));
        return runs
            .OrderByDescending(run => run.finishedAt ?? run.lastOutputAt ?? run.startedAt ?? run.queuedAt)
            .ToList();
    }

    public WorkflowTab? TabForPrompt(string? prompt) => TabForPrompt(PromptId.FromNullable(prompt));

    public WorkflowTab? TabForPrompt(PromptId? prompt) =>
        prompt is { } promptId && _promptToTab.TryGetValue(promptId, out WorkflowTab? tab)
            ? tab
            : null;

    public WorkflowTab? TabForOutput(OutputId? output) =>
        output is { } outputId && _outputToTab.TryGetValue(outputId, out WorkflowTab? tab)
            ? tab
            : null;

    public WorkflowId? WorkflowForPrompt(string? prompt) =>
        TabForPrompt(prompt) is { } tab ? WorkflowId.From(tab.ID) : null;

    public string? GetLabel(string? wid) =>
        (wid is null ? null : this[wid]) is { } tab ? GetLabel(tab) : null;

    public NodeOutput AddOutput(
        WorkflowTab tab,
        int width,
        int height,
        string filename,
        PromptId? prompt = null,
        NodeId? outputNode = null,
        byte[]? imageBytes = null)
    {
        NodeOutput entry = tab.AddOutput(width, height, filename, prompt, outputNode, imageBytes);
        _outputToTab[entry.output] = tab;
        _globalOutputIds.Add(entry.output);
        if (prompt is { } promptId && !promptId.IsEmpty)
            _promptToTab.TryAdd(promptId, tab);
        _selectedGlobalOutput = entry.output;
        return entry;
    }

    public void RecordLivePreview(WorkflowTab tab, PromptId? prompt, double createdAt)
    {
        tab.RecordLivePreview(prompt, createdAt);
        if (prompt is { } promptId && !promptId.IsEmpty)
            _promptToTab.TryAdd(promptId, tab);
    }

    public IReadOnlyList<NodeOutput> EntriesForWorkflow(string? workflow) =>
        EntriesForWorkflow(WorkflowId.FromNullable(workflow));

    public IReadOnlyList<NodeOutput> EntriesForWorkflow(WorkflowId? workflow)
    {
        if (workflow is not { } workflowId) return [];
        return this[workflowId]?.Entries() ?? [];
    }

    public IReadOnlyList<NodeOutput> HistoryEntries(WorkflowId? workflow = null)
    {
        if (workflow is { } workflowId)
            return EntriesForWorkflow(workflowId).OrderByDescending(entry => entry.ordinal).ToList();

        List<NodeOutput> entries = [];
        for (int i = _globalOutputIds.Count - 1; i >= 0; i--)
        {
            OutputId output = _globalOutputIds[i];
            NodeOutput? entry = GetOutput(output);
            if (entry is not null) entries.Add(entry);
        }
        return entries;
    }

    public NodeOutput? GetOutput(string? output) => GetOutput(OutputId.FromNullable(output));

    public NodeOutput? GetOutput(OutputId? output)
    {
        if (output is not { } outputId) return null;
        return TabForOutput(outputId)?.GetOutput(outputId);
    }

    public NodeOutput? GetLatestOutput(WorkflowId? workflow, NodeId node) =>
        workflow is { } workflowId ? this[workflowId]?.LatestOutputForNode(node) : null;

    public void RemoveEntriesForPrompt(PromptId prompt)
    {
        WorkflowTab? tab = TabForPrompt(prompt);
        if (tab is null) return;
        List<NodeOutput> removed = tab.RemoveEntriesForPrompt(prompt);
        foreach (NodeOutput entry in removed)
        {
            _outputToTab.Remove(entry.output);
            _globalOutputIds.Remove(entry.output);
            OutputRemoved?.Invoke(entry.output);
        }
        PromptRemoved?.Invoke(prompt);
        _promptToTab.Remove(prompt);
        SyncGlobalSelection();
    }

    /// <summary>
    /// Select a history entry as the active/displayed output for its workflow.
    /// Optionally pulls focus to the owning workflow tab. Called from
    /// <see cref="HistoryUI"/> primary-click and context-menu paths — the name
    /// reflects the consumer-side verb (HistoryUI is the legitimate caller).
    /// </summary>
    public bool SelectOutputEntry(NodeOutput entry, bool focusWorkflow = false)
    {
        WorkflowTab? tab = TabForOutput(entry.output) ?? this[entry.workflow];
        if (tab is null)
        {
            _log.TraceEvent("workspace.output.select",
                $"output={entry.output} result=missing");
            return false;
        }
        bool selected = tab.SelectOutput(entry.output);
        if (!selected) return false;
        _selectedGlobalOutput = entry.output;
        if (focusWorkflow) Activate(tab.ID);
        _log.TraceEvent("workspace.output.select", $"workflow={tab.ID} result=selected");
        return selected;
    }

    public bool RevealOutputEntry(NodeOutput entry, string target = "bench")
    {
        // openWindow trace param was dropped when window-routing moved out of
        // OomfiWorkspace; keep target= as the only routing hint here.
        _log.TraceEvent("workspace.output.reveal", $"output={entry.output} target={target}");
        return RevealHistoryEntry(entry.output);
    }

    public bool RevealHistoryEntry(string output) => RevealHistoryEntry(OutputId.From(output));

    public bool RevealHistoryEntry(OutputId output)
    {
        NodeOutput? entry = SelectHistoryEntry(output);
        if (entry is null)
        {
            _log.TraceEvent("workspace.history.reveal",
                $"output={output} result=missing");
            return false;
        }
        Activate(entry.workflow);
        // if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.history.reveal",
            $"output={entry.output} workflow={entry.workflow} result=revealed");
        return true;
    }

    public bool RevealPrompt(string prompt, string? openWindow = null) =>
        RevealPrompt(PromptId.From(prompt), openWindow);

    public bool RevealPrompt(PromptId prompt, string? openWindow = null)
    {
        PromptRun? run = GetRun(prompt);
        if (run is null)
        {
            _log.TraceEvent("workspace.prompt.reveal", $"prompt={prompt} open={openWindow} result=missing");
            return false;
        }
        Activate(run.workflow);
        if (run.outputs.Count > 0)
        {
            _log.TraceEvent("workspace.prompt.reveal",
                $"prompt={prompt} workflow={run.workflow} open={openWindow} " +
                $"outputs={run.outputs.Count} result=history_entry");
            return RevealHistoryEntry(run.outputs[^1]);
        }
        // if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.prompt.reveal", $"prompt={prompt} workflow={run.workflow} open={openWindow} result=window_only");
        return true;
    }

    public NodeOutput? GetSelectedHistoryEntry(WorkflowId? workflow = null)
    {
        if (workflow is { } workflowId)
            return this[workflowId]?.DisplayEntry();
        return GetOutput(_selectedGlobalOutput)
               ?? (_globalOutputIds.Count > 0 ? GetOutput(_globalOutputIds[^1]) : null);
    }

    public NodeOutput? GetSelectedHistoryEntry(string? workflow) =>
        GetSelectedHistoryEntry(WorkflowId.FromNullable(workflow));

    public NodeOutput? SelectHistoryEntry(string? output) =>
        SelectHistoryEntry(OutputId.FromNullable(output));

    public NodeOutput? SelectHistoryEntry(OutputId? output)
    {
        NodeOutput? entry = GetOutput(output);
        if (entry is null) return null;
        SelectOutputEntry(entry, true);
        return entry;
    }

    public NodeOutput? SelectRelativeHistoryEntry(int step, WorkflowId? workflow = null)
    {
        IReadOnlyList<NodeOutput> source = workflow is null ? HistoryEntries() : EntriesForWorkflow(workflow);
        List<NodeOutput> entries = source
            .OrderByDescending(entry => entry.ordinal)
            .ToList();
        if (entries.Count == 0) return null;
        NodeOutput? current = GetSelectedHistoryEntry(workflow);
        if (current is null) return SelectHistoryEntry(entries[0].output);
        int index = entries.FindIndex(entry => entry.output == current.output);
        if (index < 0) return SelectHistoryEntry(entries[0].output);
        NodeOutput target = entries[Math.Max(0, Math.Min(entries.Count - 1, index + step))];
        return SelectHistoryEntry(target.output);
    }

    public NodeOutput? SelectRelativeHistoryEntry(int step, string? workflow) =>
        SelectRelativeHistoryEntry(step, WorkflowId.FromNullable(workflow));

    public NodeOutput? GetDisplayEntry(WorkflowId? workflow)
    {
        return workflow is { } workflowId
            ? this[workflowId]?.DisplayEntry()
            : null;
    }

    public NodeOutput? GetDisplayEntry(string? workflow) =>
        GetDisplayEntry(WorkflowId.FromNullable(workflow));

    public PromptId? GetLivePreviewPrompt(WorkflowId? workflow) =>
        workflow is { } workflowId ? this[workflowId]?.LatestPreviewPrompt() : null;

    private void SyncGlobalSelection()
    {
        if (_selectedGlobalOutput is { } selected && _outputToTab.ContainsKey(selected))
            return;
        _selectedGlobalOutput = _globalOutputIds.Count > 0 ? _globalOutputIds[^1] : null;
    }

    // /// <summary>Project the live multi-workflow session into prefs before writing.</summary>
    // public bool Capture()
    // {
    //     IReadOnlyList<WorkspaceTab> tabs = _workspace.Tabs;
    //     if (tabs.Count == 0)
    //     {
    //         _log.TraceEvent("workspace.session.capture.skipped", "no_tabs");
    //         return false;
    //     }
    //
    //     CaptureEditorTabs();
    //     List<WorkflowTabSessionPrefs> sessionTabs = new();
    //     foreach (WorkspaceTab tab in tabs)
    //     {
    //         JsonObject? workflowData = tab.Workflow is null
    //             ? null
    //             : JsonHelpers.LegacyObjectToJsonNode(WorkflowIO.SerializeWorkflowData(tab.Workflow)) as JsonObject;
    //         sessionTabs.Add(new WorkflowTabSessionPrefs
    //         {
    //             TabId        = tab.ID,
    //             Name         = tab.name,
    //             BirthName    = tab.birthName,
    //             NameOrigin   = tab.NameOrigin,
    //             SavePath     = tab.savePath,
    //             WorkflowData = workflowData,
    //             Editor       = tab.EditorSession ?? new EditorSessionState()
    //         });
    //     }
    //     WorkflowSessionPrefs session = new()
    //     {
    //         ActiveTabId    = _workspace.ActiveId ?? string.Empty,
    //         NextTabCounter = _workspace.TabCounter,
    //         Tabs           = sessionTabs
    //     };
    //     if (session.Equals(_prefs.Get<WorkflowSessionPrefs>())) return false;
    //     _prefs.Save(session);
    //     _log.TraceEvent("workspace.session.captured", $"tab_count={sessionTabs.Count}");
    //     return true;
    // }

    // /// <summary>Restore the last live workspace session from prefs.</summary>
    // public bool Restore()
    // {
    //     WorkflowSessionPrefs session = _prefs.Get<WorkflowSessionPrefs>();
    //     if (session.Tabs.Count == 0)
    //     {
    //         _log.TraceEvent("workspace.session.restore.skipped", "empty");
    //         return false;
    //     }
    //
    //     _log.TraceBoundary("workspace.session.restore.begin", $"tab_count={session.Tabs.Count}");
    //
    //     int             restored = 0;
    //     HashSet<string> seenIds  = new();
    //     foreach (WorkflowTabSessionPrefs entry in session.Tabs)
    //     {
    //         WorkflowGraph? workflow     = null;
    //         string         source       = "workflow_data";
    //         JsonObject?    workflowData = entry.WorkflowData;
    //         if (workflowData is not null)
    //         {
    //             try
    //             {
    //                 workflow = WorkflowIO.LoadWorkflowData(workflowData, _net.nodeCatalog);
    //             } catch (Exception ex)
    //             {
    //                 _log.TraceWarn("workspace.session.restore.payload_failed", ex.GetType().Name);
    //             }
    //         }
    //         if (workflow is null && !string.IsNullOrEmpty(entry.SavePath))
    //         {
    //             string? path = entry.SavePath;
    //             if (File.Exists(path))
    //             {
    //                 try
    //                 {
    //                     workflow = WorkflowIO.LoadWorkflow(path, _net.nodeCatalog);
    //                     source   = "save_path";
    //                 } catch (Exception ex)
    //                 {
    //                     _log.TraceWarn("workspace.session.restore.path_load_failed", ex.GetType().Name);
    //                 }
    //             } else
    //             {
    //                 _log.TraceWarn("workspace.session.restore.path_missing", path);
    //             }
    //         }
    //         if (workflow is null)
    //         {
    //             _log.TraceWarn("workspace.session.restore.tab_skipped", entry.TabId);
    //             continue;
    //         }
    //
    //         string tabId                          = string.IsNullOrEmpty(entry.TabId) ? WorkspaceTab.ShortId() : entry.TabId;
    //         while (seenIds.Contains(tabId)) tabId = WorkspaceTab.ShortId();
    //         seenIds.Add(tabId);
    //
    //         string name = entry.Name;
    //         if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(entry.SavePath))
    //             name = Path.GetFileNameWithoutExtension(entry.SavePath);
    //         if (string.IsNullOrEmpty(name))
    //             name = _workspace.GenerateNextName();
    //
    //         string birthName = WorkflowNaming.InferBirthName(entry.BirthName, name);
    //         SessionNameOrigin nameOrigin = WorkflowNaming.InferNameOrigin(
    //             entry.NameOrigin.ToSerial(),
    //             name,
    //             entry.SavePath,
    //             birthName);
    //
    //         WorkspaceTab restoredTab = _workspace.Create(
    //             name,
    //             workflow,
    //             entry.SavePath,
    //             tabId,
    //             entry.Editor,
    //             birthName,
    //             nameOrigin);
    //         _log.TraceEvent("workspace.session.restore.tab", $"source={source} id={restoredTab.ID}");
    //         restored++;
    //     }
    //
    //     if (restored <= 0)
    //     {
    //         _log.TraceWarn("workspace.session.restore.skipped", "no_tabs_restored");
    //         return false;
    //     }
    //
    //     _workspace.RestoreCounter(session.NextTabCounter);
    //
    //     string activeId = session.ActiveTabId;
    //     if (!string.IsNullOrEmpty(activeId) && _workspace.GetTab(activeId) is not null)
    //         _workspace.SetActive(activeId);
    //
    //     _log.TraceEvent("workspace.session.restored", $"tab_count={restored}");
    //     return true;
    // }

    // /// <summary>Pull live node-editor camera/selection state back onto workspace tabs.</summary>
    // private void CaptureEditorTabs()
    // {
    //     IReadOnlyDictionary<string, EditorSessionState> snapshots = _windowset.SnapshotEditorTabs();
    //     foreach (WorkspaceTab tab in _workspace.Tabs)
    //     {
    //         if (!snapshots.TryGetValue(tab.ID, out EditorSessionState? snapshot)) continue;
    //         EditorSessionState? prev = tab.EditorSession;
    //         if (!Equals(snapshot, prev))
    //             _log.TraceTransition("workspace.session.editor_state", prev?.ToString() ?? "null", snapshot?.ToString() ?? "null");
    //         tab.EditorSession = snapshot;
    //     }
    // }
}
