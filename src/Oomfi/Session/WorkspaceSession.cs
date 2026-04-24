// TODO[integration]: AppWorkspace, AppWindowSet, NodeRegistry, PrefsRegistry,
// WorkflowSessionPrefs, WorkflowTabSessionPrefs, ActiveLayoutPrefs are all
// ported by sibling workers. WorkspaceSession coordinates them on the main
// thread; the interfaces here are shaped to match the Python contract so
// integration is a pure reference swap.

using System.Text.Json.Nodes;
using Oomfi.Platform;
using Oomfi.Platform;


namespace Oomfi;

/// <summary>
/// Own persisted workspace-session capture and restore.
///
/// <para>
/// The live tab/workflow authority stays on <c>AppWorkspace</c>. This
/// actor owns only the durable projection: snapshot editor state,
/// serialize workflows into prefs, and restore them back into the live
/// workspace on boot.
/// </para>
///
/// Direct port of Python <c>oomfi.session.workspace_session.WorkflowSession</c>.
/// (Class kept under the cleaner name <c>WorkspaceSession</c> to match the
/// file name and the conceptual scope; Python kept both names for
/// historical reasons.)
/// </summary>
public sealed class WorkspaceSession
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.workspace_session");

    private readonly AppWorkspace  _workspace;
    private readonly NodeRegistry  _registry;
    private readonly PrefsRegistry _prefs;
    private readonly AppWindowSet  _windowset;

    public WorkspaceSession(
        AppWorkspace workspace,
        NodeRegistry registry,
        PrefsRegistry prefs,
        AppWindowSet windowset)
    {
        _workspace = workspace;
        _registry  = registry;
        _prefs     = prefs;
        _windowset = windowset;
    }

    private string ActivePreset => _prefs.Get<ActiveLayoutPrefs>().Value;

    /// <summary>Project the live multi-workflow session into prefs before writing.</summary>
    public bool Capture()
    {
        IReadOnlyList<WorkflowTab> tabs = _workspace.Tabs;
        if (tabs.Count == 0)
        {
            _trace.TraceEvent("workspace.session.capture.skipped", "no_tabs");
            return false;
        }

        CaptureEditorTabs();
        List<WorkflowTabSessionPrefs> sessionTabs = new();
        foreach (WorkflowTab tab in tabs)
        {
            JsonObject? workflowData = tab.Workflow is null
                ? null
                : JsonHelpers.LegacyObjectToJsonNode(WorkflowIo.SerializeWorkflowData(tab.Workflow)) as JsonObject;
            sessionTabs.Add(new WorkflowTabSessionPrefs
            {
                TabId        = tab.ID,
                Name         = tab.Name,
                BirthName    = tab.BirthName,
                NameOrigin   = tab.NameOrigin,
                SavePath     = tab.SavePath,
                WorkflowData = workflowData,
                Editor       = tab.EditorSession ?? new EditorSessionState()
            });
        }
        WorkflowSessionPrefs session = new()
        {
            ActiveTabId    = _workspace.ActiveId ?? string.Empty,
            NextTabCounter = _workspace.TabCounter,
            Tabs           = sessionTabs
        };
        if (session.Equals(_prefs.Get<WorkflowSessionPrefs>())) return false;
        _prefs.Save(session);
        _trace.TraceEvent("workspace.session.captured", $"tab_count={sessionTabs.Count}");
        return true;
    }

    /// <summary>Restore the last live workspace session from prefs.</summary>
    public bool Restore()
    {
        WorkflowSessionPrefs session = _prefs.Get<WorkflowSessionPrefs>();
        if (session.Tabs.Count == 0)
        {
            _trace.TraceEvent("workspace.session.restore.skipped", "empty");
            return false;
        }

        _trace.TraceBoundary("workspace.session.restore.begin", $"tab_count={session.Tabs.Count}");

        int             restored = 0;
        HashSet<string> seenIds  = new();
        foreach (WorkflowTabSessionPrefs entry in session.Tabs)
        {
            WorkflowGraph? workflow     = null;
            string            source       = "workflow_data";
            JsonObject?    workflowData = entry.WorkflowData;
            if (workflowData is not null)
            {
                try
                {
                    workflow = WorkflowIo.LoadWorkflowData(workflowData, _registry);
                }
                catch (Exception ex)
                {
                    _trace.TraceWarn("workspace.session.restore.payload_failed", ex.GetType().Name);
                }
            }
            if (workflow is null && !string.IsNullOrEmpty(entry.SavePath))
            {
                string? path = entry.SavePath;
                if (File.Exists(path))
                {
                    try
                    {
                        workflow = WorkflowIo.LoadWorkflow(path, _registry);
                        source   = "save_path";
                    }
                    catch (Exception ex)
                    {
                        _trace.TraceWarn("workspace.session.restore.path_load_failed", ex.GetType().Name);
                    }
                }
                else
                {
                    _trace.TraceWarn("workspace.session.restore.path_missing", path);
                }
            }
            if (workflow is null)
            {
                _trace.TraceWarn("workspace.session.restore.tab_skipped", entry.TabId);
                continue;
            }

            string tabId                             = string.IsNullOrEmpty(entry.TabId) ? WorkflowTab.ShortId() : entry.TabId;
            while (seenIds.Contains(tabId)) tabId = WorkflowTab.ShortId();
            seenIds.Add(tabId);

            string name = entry.Name;
            if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(entry.SavePath))
                name = Path.GetFileNameWithoutExtension(entry.SavePath);
            if (string.IsNullOrEmpty(name))
                name = _workspace.GenerateNextName();

            string birthName = WorkflowNaming.InferBirthName(entry.BirthName, name);
            WorkflowNameOrigin nameOrigin = WorkflowNaming.InferNameOrigin(
                entry.NameOrigin.ToSerial(),
                name,
                entry.SavePath,
                birthName);

            WorkflowTab restoredTab = _workspace.Create(
                name,
                workflow,
                entry.SavePath,
                tabId,
                entry.Editor,
                birthName,
                nameOrigin);
            _trace.TraceEvent("workspace.session.restore.tab", $"source={source} id={restoredTab.ID}");
            restored++;
        }

        if (restored <= 0)
        {
            _trace.TraceWarn("workspace.session.restore.skipped", "no_tabs_restored");
            return false;
        }

        _workspace.RestoreCounter(session.NextTabCounter);

        string activeId = session.ActiveTabId;
        if (!string.IsNullOrEmpty(activeId) && _workspace.GetTab(activeId) is not null)
            _workspace.Activate(activeId);

        _trace.TraceEvent("workspace.session.restored", $"tab_count={restored}");
        return true;
    }

    /// <summary>Pull live node-editor camera/selection state back onto workspace tabs.</summary>
    private void CaptureEditorTabs()
    {
        IReadOnlyDictionary<string, EditorSessionState> snapshots = _windowset.SnapshotEditorTabs();
        foreach (WorkflowTab tab in _workspace.Tabs)
        {
            if (!snapshots.TryGetValue(tab.ID, out EditorSessionState? snapshot)) continue;
            EditorSessionState? prev = tab.EditorSession;
            if (!Equals(snapshot, prev))
                _trace.TraceTransition("workspace.session.editor_state", prev?.ToString() ?? "null", snapshot?.ToString() ?? "null");
            tab.EditorSession = snapshot;
        }
    }
}

// (IAppWorkspace / IAppWindowSet placeholder interfaces deleted — their
// concrete peers exist in the same assembly now, so WorkspaceSession takes
// the real types directly. Per the project's no-habitat-thinking rule:
// interfaces exist for decoupling, not heritage.)
