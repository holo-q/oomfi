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
    //     // RefreshAutoName(wid, "tab_activated");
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
        NodeOutputStore.WorkflowState? selected = _net.outputs[entry.id];
        if (selected is null)
        {
            _log.TraceEvent("workspace.output.select",
                $"entry={entry.id} result=missing");
            return false;
        }
        if (focusWorkflow) Activate(selected.WorkflowID);
        _log.TraceEvent("workspace.output.select", $"entry={selected.id} workflow={selected.WorkflowID} result=selected");
        return true;
    }

    public bool RevealOutputEntry(NodeOutput entry, string target = "bench")
    {
        _log.TraceEvent("workspace.output.reveal", $"entry={entry.id} target={target} open={openWindow}");
        return RevealHistoryEntry(entry.id);
    }

    public bool RevealHistoryEntry(string entryId)
    {
        NodeOutput? entry = SelectHistoryEntry(entryId);
        if (entry is null)
        {
            _log.TraceEvent("workspace.history.reveal",
                $"entry={entryId} open={openWindow} result=missing");
            return false;
        }
        Activate(entry.workflowID);
        // if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.history.reveal",
            $"entry={entry.id} workflow={entry.workflowID} open={openWindow} result=revealed");
        return true;
    }

    public bool RevealPrompt(string ppid, string? openWindow = null)
    {
        PromptRun? run = _net.GetRun(ppid);
        if (run is null)
        {
            _log.TraceEvent("workspace.prompt.reveal", $"prompt={ppid} open={openWindow} result=missing");
            return false;
        }
        Activate(run.wid);
        if (run.outputIds.Count > 0)
        {
            _log.TraceEvent("workspace.prompt.reveal",
                $"prompt={ppid} workflow={run.wid} open={openWindow} " +
                $"outputs={run.outputIds.Count} result=history_entry");
            return RevealHistoryEntry(run.outputIds[^1]);
        }
        // if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.prompt.reveal", $"prompt={ppid} workflow={run.wid} open={openWindow} result=window_only");
        return true;
    }

    public NodeOutputStore.WorkflowState? GetSelectedHistoryEntry(string? wid = null)
    {
        if (!string.IsNullOrEmpty(wid))
            return SelectedOutput(wid);

        NodeOutputStore.WorkflowState? hit = GetEntryById(_selectedGlobalOutputId);
        if (hit is not null) return hit;
        if (_globalOutputIds.Count > 0) return GetEntryById(_globalOutputIds[^1]);
        return null;
    }

    public NodeOutputStore.WorkflowState? SelectHistoryEntry(string? eid)
    {
        NodeOutputStore.WorkflowState? entry = GetEntryById(eid);
        if (entry is null) return null;
        SelectOutput(entry.WorkflowID, entry.ID);
        _selectedGlobalOutputId = entry.ID;
        return entry;
    }

    public NodeOutputStore.WorkflowState? SelectRelativeHistoryEntry(int step, string? wid = null)
    {
        List<NodeOutputStore.WorkflowState> entries = GetOrderedEntries(wid);
        if (entries.Count == 0) return null;
        NodeOutputStore.WorkflowState? current = GetSelectedHistoryEntry(wid);
        if (current is null) return SelectHistoryEntry(entries[0].ID);
        int index = entries.FindIndex(e => e.ID == current.ID);
        if (index < 0) return SelectHistoryEntry(entries[0].ID);
        NodeOutputStore.WorkflowState target = entries[Math.Max(0, Math.Min(entries.Count - 1, index + step))];
        return SelectHistoryEntry(target.ID);
    }

    public NodeOutputStore.WorkflowState? GetDisplayEntry(string? wid)
    {
        WorkflowHistory? state = this[wid];
        if (state is null) return null;
        if (state.livePreview is not null) return state.livePreview;
        return SelectedOutput(wid);
    }

    private void Release(int texid)
    {
        if (_onReleaseTexture is null || texid == 0) return;
        _onReleaseTexture(texid);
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
