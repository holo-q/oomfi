// TODO[integration]: AppWorkspace, AppWindowSet, NodeRegistry, PrefsRegistry,
// WorkflowSessionPrefs, WorkflowTabSessionPrefs, ActiveLayoutPrefs are all
// ported by sibling workers. WorkspaceSession coordinates them on the main
// thread; the interfaces here are shaped to match the Python contract so
// integration is a pure reference swap.
using Oomfi.Platform;
using Oomfi.Platform;
using Oomfi.Prefs;

namespace Oomfi.Session;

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
    static readonly TraceLogger _trace = TraceLogger.Get("oomfi.workspace_session");

    readonly IAppWorkspace _workspace;
    readonly NodeRegistry _registry;
    readonly IPrefsRegistry _prefs;
    readonly IAppWindowSet _windowset;

    public WorkspaceSession(
        IAppWorkspace workspace,
        NodeRegistry registry,
        IPrefsRegistry prefs,
        IAppWindowSet windowset)
    {
        _workspace = workspace;
        _registry  = registry;
        _prefs     = prefs;
        _windowset = windowset;
    }

    string ActivePreset => _prefs.Get<ActiveLayoutPrefs>().Value;

    /// <summary>Project the live multi-workflow session into prefs before writing.</summary>
    public bool Capture()
    {
        var tabs = _workspace.Tabs;
        if (tabs.Count == 0)
        {
            _trace.TraceEvent("workspace.session.capture.skipped", "no_tabs");
            return false;
        }

        CaptureEditorTabs();
        var sessionTabs = new List<WorkflowTabSessionPrefs>();
        foreach (var tab in tabs)
        {
            var workflowData = tab.Workflow is null
                ? null
                : WorkflowIO.SerializeWorkflowData(tab.Workflow);
            sessionTabs.Add(new WorkflowTabSessionPrefs
            {
                TabId        = tab.Id,
                Name         = tab.Name,
                BirthName    = tab.BirthName,
                NameOrigin   = tab.NameOrigin,
                SavePath     = tab.SavePath,
                WorkflowData = workflowData,
                Editor       = tab.EditorSession ?? new EditorSessionState(),
            });
        }
        var session = new WorkflowSessionPrefs
        {
            ActiveTabId     = _workspace.ActiveId ?? string.Empty,
            NextTabCounter  = _workspace.TabCounter,
            Tabs            = sessionTabs,
        };
        if (session.Equals(_prefs.Get<WorkflowSessionPrefs>())) return false;
        _prefs.Save(session);
        _trace.TraceEvent("workspace.session.captured", $"tab_count={sessionTabs.Count}");
        return true;
    }

    /// <summary>Restore the last live workspace session from prefs.</summary>
    public bool Restore()
    {
        var session = _prefs.Get<WorkflowSessionPrefs>();
        if (session.Tabs.Count == 0)
        {
            _trace.TraceEvent("workspace.session.restore.skipped", "empty");
            return false;
        }

        _trace.TraceBoundary("workspace.session.restore.begin", $"tab_count={session.Tabs.Count}");

        var restored = 0;
        var seenIds = new HashSet<string>();
        foreach (var entry in session.Tabs)
        {
            WorkflowGraph? workflow = null;
            var source = "workflow_data";
            var workflowData = entry.WorkflowData;
            if (workflowData is not null)
            {
                try
                {
                    workflow = WorkflowIO.LoadWorkflowData(workflowData, _registry);
                }
                catch (Exception ex)
                {
                    _trace.TraceWarn("workspace.session.restore.payload_failed", ex.GetType().Name);
                }
            }
            if (workflow is null && !string.IsNullOrEmpty(entry.SavePath))
            {
                var path = entry.SavePath;
                if (File.Exists(path))
                {
                    try
                    {
                        workflow = WorkflowIO.LoadWorkflow(path, _registry);
                        source = "save_path";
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

            var tabId = string.IsNullOrEmpty(entry.TabId) ? WorkflowTab.ShortId() : entry.TabId;
            while (seenIds.Contains(tabId)) tabId = WorkflowTab.ShortId();
            seenIds.Add(tabId);

            var name = entry.Name;
            if (string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(entry.SavePath))
                name = Path.GetFileNameWithoutExtension(entry.SavePath);
            if (string.IsNullOrEmpty(name))
                name = _workspace.GenerateNextName();

            var birthName  = WorkflowNaming.InferBirthName(entry.BirthName, name);
            var nameOrigin = WorkflowNaming.InferNameOrigin(
                entry.NameOrigin.ToSerial(),
                name,
                entry.SavePath,
                birthName);

            var restoredTab = _workspace.Create(
                name,
                workflow,
                savePath:      entry.SavePath,
                tabId:         tabId,
                editorSession: entry.Editor,
                birthName:     birthName,
                nameOrigin:    nameOrigin);
            _trace.TraceEvent("workspace.session.restore.tab", $"source={source} id={restoredTab.Id}");
            restored++;
        }

        if (restored <= 0)
        {
            _trace.TraceWarn("workspace.session.restore.skipped", "no_tabs_restored");
            return false;
        }

        _workspace.RestoreCounter(session.NextTabCounter);

        var activeId = session.ActiveTabId;
        if (!string.IsNullOrEmpty(activeId) && _workspace.GetTab(activeId) is not null)
            _workspace.Activate(activeId);

        _trace.TraceEvent("workspace.session.restored", $"tab_count={restored}");
        return true;
    }

    /// <summary>Pull live node-editor camera/selection state back onto workspace tabs.</summary>
    void CaptureEditorTabs()
    {
        var snapshots = _windowset.SnapshotEditorTabs();
        foreach (var tab in _workspace.Tabs)
        {
            if (!snapshots.TryGetValue(tab.Id, out var snapshot)) continue;
            var prev = tab.EditorSession;
            if (!object.Equals(snapshot, prev))
                _trace.TraceTransition("workspace.session.editor_state", prev?.ToString() ?? "null", snapshot?.ToString() ?? "null");
            tab.EditorSession = snapshot;
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────
// Integration seams — shaped to match Python contract, defined as
// interfaces / placeholder types so WorkspaceSession compiles ahead of
// its sibling workers.
// ─────────────────────────────────────────────────────────────────────────

/// <summary>Minimum surface WorkspaceSession needs from AppWorkspace.</summary>
public interface IAppWorkspace
{
    IReadOnlyList<WorkflowTab> Tabs { get; }
    string? ActiveId { get; }
    int TabCounter { get; }
    bool Bootstrapped { get; }
    WorkflowTab? Active { get; }

    WorkflowTab Create(
        string name,
        WorkflowGraph workflow,
        string? savePath = null,
        string? tabId = null,
        EditorSessionState? editorSession = null,
        string? birthName = null,
        WorkflowNameOrigin? nameOrigin = null);
    WorkflowTab? GetTab(string tabId);
    void Activate(string tabId);
    void RestoreCounter(int counter);
    string GenerateNextName();
}

/// <summary>Minimum surface WorkspaceSession needs from AppWindowSet.</summary>
public interface IAppWindowSet
{
    IReadOnlyDictionary<string, EditorSessionState?> SnapshotEditorTabs();
}
