using System.Text.Json.Nodes;

using Oomfi.Platform;

using Vibekit.Platform.Storage;

namespace Oomfi;

public class OomfiWorkspace : Workspace<WorkflowTab>
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(OomfiWorkspace));

    private readonly ComfyNet      _net;
    private readonly PrefsRegistry _prefs;
    private readonly Notifier?     _notifier;

    public OomfiWorkspace(ComfyNet net, PrefsRegistry prefs, Notifier? notifier)
    {
        _net      = net;
        _prefs    = prefs;
        _notifier = notifier;
    }

    protected override WorkflowTab MakeTab() => throw new NotImplementedException();

    protected override void OnActivated(WorkflowTab tab)
    {
        throw new NotImplementedException();
    }

    /// <summary>Open the initial tab set once startup dependencies have settled.</summary>
    public void Bootstrap()
    {
        AddTab();
        _log.TraceEvent("workspace.session.bootstrap_blank", "tabs=1");
    }

    // protected override void OnActivated(WorkflowWorkspaceTab workspaceTab)
    // {
    //     // _net.outputs.SetWorkflowLabel(tab.ID, tab.Name);
    //     // Poll version-based auto-name on every tab switch — catches
    //     // mutations that occurred while this tab was inactive.
    //     // RefreshAutoName(workflow, "tab_activated");
    //
    //     if (workspaceTab.Workflow is not null)
    //     {
    //         _windowset.ActivateEditorTab(
    //             workspaceTab.ID, workspaceTab.Workflow,
    //             _delegate,
    //             workspaceTab.Undoable,
    //             workspaceTab.EditorSession);
    //     }
    // }

    public bool ActivateAndFocus(NodeOutput entry, bool focusWorkflow = false)
    {
        NodeOutputStore.WorkflowState? selected = _net.outputs[entry.workflow];
        if (selected is null)
        {
            _log.TraceEvent("workspace.output.select",
                $"output={entry.output} result=missing");
            return false;
        }
        if (focusWorkflow) Activate(selected.workflow);
        _log.TraceEvent("workspace.output.select", $"workflow={selected.workflow} result=selected");
        return true;
    }

    public bool RevealOutputEntry(NodeOutput entry, string target = "bench")
    {
        _log.TraceEvent("workspace.output.reveal", $"output={entry.output} target={target} open={openWindow}");
        return RevealHistoryEntry(entry.output);
    }

    public bool RevealHistoryEntry(string output) => RevealHistoryEntry(OutputId.From(output));

    public bool RevealHistoryEntry(OutputId output)
    {
        NodeOutput? entry = SelectHistoryEntry(output);
        if (entry is null)
        {
            _log.TraceEvent("workspace.history.reveal",
                $"output={output} open={openWindow} result=missing");
            return false;
        }
        Activate(entry.workflow);
        // if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.history.reveal",
            $"output={entry.output} workflow={entry.workflow} open={openWindow} result=revealed");
        return true;
    }

    public bool RevealPrompt(string prompt, string? openWindow = null) =>
        RevealPrompt(PromptId.From(prompt), openWindow);

    public bool RevealPrompt(PromptId prompt, string? openWindow = null)
    {
        PromptRun? run = _net.GetRun(prompt);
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
        // TODO selection state is being collapsed into NodeOutputStore. Until
        // the old global-selection fields return, display entry is the
        // smallest faithful "selected" surface.
        return _net.outputs.DisplayEntry(workflow);
    }

    public NodeOutput? GetSelectedHistoryEntry(string? workflow) =>
        GetSelectedHistoryEntry(WorkflowId.FromNullable(workflow));

    public NodeOutput? SelectHistoryEntry(string? output) =>
        SelectHistoryEntry(OutputId.FromNullable(output));

    public NodeOutput? SelectHistoryEntry(OutputId? output)
    {
        NodeOutput? entry = _net.outputs.GetOutput(output);
        if (entry is null) return null;
        Activate(entry.workflow);
        // _selectedGlobalOutput = entry.output;
        return entry;
    }

    public NodeOutput? SelectRelativeHistoryEntry(int step, WorkflowId? workflow = null)
    {
        List<NodeOutput> entries = _net.outputs
            .EntriesForWorkflow(workflow)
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
        return _net.outputs.DisplayEntry(workflow);
    }

    public NodeOutput? GetDisplayEntry(string? workflow) =>
        GetDisplayEntry(WorkflowId.FromNullable(workflow));

    private void Release(TextureId texture)
    {
        if (_onReleaseTexture is null || texture.IsNone) return;
        _onReleaseTexture(texture);
    }

    // private void SyncGlobalSelection()
    // {
    //     if (_selectedGlobalOutputId is not null && _outputs.ContainsKey(_selectedGlobalOutputId))
    //         return;
    //     _selectedGlobalOutputId = _globalOutputIds.Count > 0 ? _globalOutputIds[^1] : null;
    // }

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
