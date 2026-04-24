using Vibekit.Core.Chrome;
using Vibekit.Platform.Undo;
using Vibekit.Tracing;

// Port of oomfi/app_workspace.py — the live multi-workflow workspace.
namespace Oomfi;

/// <summary>
/// Own the live multi-workflow workspace surface.
///
/// This actor owns the open tabs, active workflow, history reveal routing,
/// and startup bootstrap policy. Persisted session capture/restore lives
/// on the subordinate <see cref="Session"/> actor instead of being mixed
/// into the live workspace authority.
/// </summary>
public sealed class AppWorkspace : IWorkflowWorkspace
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.app_workspace");

    private readonly NodeRegistry          _registry;
    private readonly WorkflowOutputHistory _outputHistory;
    private readonly PrefsRegistry         _prefs;
    private          INodeRenderer?  _delegate;
    private readonly AppWindowSet          _windowset;
    private readonly Notifier?             _notifier;
    private          Action?               _startupLoad;
    private          bool                  _bootstrapped;
    private readonly List<WorkflowTab>     _tabs     = [];
    private          string                _activeId = "";
    private          int                   _counter;
    // Version-based polling: tracks last-seen workflow.version per tab to
    // detect topology changes and trigger auto-name refresh.
    private readonly Dictionary<string, int> _tabVersions = [];

    /// <summary>Persisted session capture/restore actor.</summary>
    //
    // Post-merge rename: the Python class ``WorkflowSession`` was folded into
    // the unified session actor now named ``WorkspaceSession`` (see
    // Session/WorkspaceSession.cs). The live multi-workflow workspace still
    // holds the subordinate persistence actor here.
    public WorkspaceSession Session { get; }

    public AppWorkspace(
        NodeRegistry registry,
        WorkflowOutputHistory outputHistory,
        PrefsRegistry prefs,
        AppWindowSet windowset,
        Notifier? notifier,
        INodeRenderer? @delegate,
        Action? startupLoad = null)
    {
        _registry      = registry;
        _outputHistory = outputHistory;
        _prefs         = prefs;
        _delegate      = @delegate;
        _windowset     = windowset;
        _notifier      = notifier;
        _startupLoad   = startupLoad;
        Session        = new WorkspaceSession(this, registry, prefs, windowset);
    }

    /// <summary>
    /// Keep workspace tab activation on the current delegate. Accepts the
    /// interface (not the abstract base) because oomfi's concrete
    /// ComfyNodeRenderDelegate implements INodeRenderDelegate directly
    /// without inheriting the NodeRenderDelegate base.
    /// </summary>
    public void BindDelegate(INodeRenderer @delegate) => _delegate = @delegate;

    /// <summary>Attach the startup-load operator after media construction.</summary>
    public void BindStartupLoad(Action startupLoad) => _startupLoad = startupLoad;

    public IReadOnlyList<WorkflowTab> Tabs         => _tabs;
    public string?                    ActiveId     => _activeId.Length == 0 ? null : _activeId;
    public bool                       Bootstrapped => _bootstrapped;
    public WorkflowTab?               Active       => GetTab(_activeId);

    IReadOnlyList<IWorkflowTab> IWorkflowWorkspace.Tabs   => _tabs;
    IWorkflowTab? IWorkflowWorkspace.              Active => Active;
    IWorkflowTab? IWorkflowWorkspace.FindById(string? workflowId) => GetTab(workflowId);

    IWorkflowTab IWorkflowWorkspace.GetOrCreate(string workflowId, string? label)
    {
        WorkflowTab? tab = GetTab(workflowId);
        if (tab is not null) return tab;
        string name = string.IsNullOrEmpty(label) ? workflowId : label;
        return Create(
            name,
            new WorkflowGraph(_registry),
            tabId: workflowId,
            birthName: name,
            nameOrigin: WorkflowNameOrigin.Default);
    }

    IWorkflowTab IWorkflowWorkspace.Create(string label, WorkflowGraph workflow) =>
        Create(
            label,
            workflow,
            birthName: label,
            nameOrigin: WorkflowNameOrigin.Default);

    string IWorkflowWorkspace.LabelFor(string? workflowId) => GetLabel(workflowId);

    void IWorkflowWorkspace.Activate(IWorkflowTab tab) => Activate(tab.ID);

    bool IWorkflowWorkspace.SelectOutputEntry(Oomfi.Platform.OutputEntry entry, bool focusWorkflow)
    {
        OutputEntry? concrete = _outputHistory.GetEntryById(entry.ID);
        return concrete is not null && SelectOutputEntry(concrete, focusWorkflow);
    }

    bool IWorkflowWorkspace.RevealOutputEntry(Oomfi.Platform.OutputEntry entry, string target)
    {
        OutputEntry? concrete = _outputHistory.GetEntryById(entry.ID);
        return concrete is not null && RevealOutputEntry(concrete, target);
    }

    public WorkflowGraph? Workflow
    {
        get => Active?.Workflow;
        set
        {
            WorkflowTab? tab                  = Active;
            if (tab is not null) tab.Workflow = value;
        }
    }

    public UndoStack? Undoable
    {
        get => Active?.Undoable;
        set
        {
            WorkflowTab? tab                  = Active;
            if (tab is not null) tab.Undoable = value;
        }
    }

    public string? LastSavePath
    {
        get => Active?.savePath;
        set
        {
            WorkflowTab? tab                  = Active;
            if (tab is not null) tab.savePath = value;
        }
    }

    public WorkflowTab? GetTab(string? wid)
    {
        if (string.IsNullOrEmpty(wid)) return null;
        return _tabs.FirstOrDefault(t => t.ID == wid);
    }

    public string GetLabel(string? wid)
    {
        if (string.IsNullOrEmpty(wid)) return "";
        WorkflowTab? tab = GetTab(wid);
        if (tab is not null) return tab.name;
        WorkflowOutputState? state = _outputHistory.GetWorkflowState(wid);
        return state?.WorkflowLabel ?? wid;
    }

    /// <summary>Current tab-naming counter (for session persistence).</summary>
    public int TabCounter => _counter;

    /// <summary>
    /// Restore the tab-naming counter from a persisted session. Only
    /// advances the counter forward — never regresses, so live tabs
    /// created during restore don't collide with restored numbering.
    /// </summary>
    public void RestoreCounter(int n)
    {
        if (n > _counter) _counter = n;
    }

    public string GenerateNextName()
    {
        _counter += 1;
        return $"Workflow {_counter}";
    }

    /// <summary>Create a new workflow tab, activate it, and wire it into the editor.</summary>
    public WorkflowTab Create(
        string name,
        WorkflowGraph workflow,
        string? savePath = null,
        string? tabId = null,
        EditorSessionState? editorSession = null,
        string birthName = "",
        WorkflowNameOrigin? nameOrigin = null)
    {
        // TODO[integration]: WorkflowNameOrigin + infer_* helpers live in
        // oomfi.graph.workflow_naming; port pending.
        WorkflowNameOrigin origin            = nameOrigin ?? WorkflowNameOrigin.Default;
        string                resolvedBirthName = string.IsNullOrEmpty(birthName) ? name : birthName;
        UndoStack          undoable          = new();
        // WorkflowTab mixes the IWorkflowTab-required properties (ID, Label,
        // Workflow) with lowerCamelCase fields for the non-contract data
        // (name, birthName, savePath). Object-initializer syntax works for
        // both shapes, so the DTO-style construction below stays idiomatic.
        WorkflowTab tab = new()
        {
            ID            = tabId ?? Guid.NewGuid().ToString("N")[..8],
            name          = name,
            birthName     = resolvedBirthName,
            NameOrigin    = origin,
            Workflow      = workflow,
            Undoable      = undoable,
            savePath      = savePath,
            EditorSession = editorSession
        };
        _tabs.Add(tab);
        _outputHistory.EnsureWorkflow(tab.ID, tab.name);
        if (tab.NameOrigin == WorkflowNameOrigin.Default)
            RefreshAutoName(tab.ID, "tab_created");
        _log.TraceEvent("workspace.tab.created",
            $"id={tab.ID} name={tab.name} restored={editorSession is not null}");
        Activate(tab.ID);
        return tab;
    }

    public bool SetTabName(
        string wid,
        string name,
        WorkflowNameOrigin? origin,
        string reason,
        string? signalFamily = null,
        string? signalNodeId = null,
        int? signalDistance = null)
    {
        WorkflowTab? tab = GetTab(wid);
        if (tab is null) return false;
        string nextName = (name ?? "").Trim();
        if (nextName.Length == 0) return false;
        WorkflowNameOrigin nextOrigin = origin ?? tab.NameOrigin;
        string                prevName   = tab.name;
        WorkflowNameOrigin prevOrigin = tab.NameOrigin;
        if (prevName == nextName && prevOrigin == nextOrigin) return false;
        tab.name       = nextName;
        tab.NameOrigin = nextOrigin;
        _outputHistory.SetWorkflowLabel(tab.ID, tab.name);
        if (prevName != nextName)
        {
            _log.TraceTransition("workspace.workflow_name",
                prevName.Length == 0 ? "none" : prevName, nextName);
        }
        return true;
    }

    public bool RefreshAutoName(string wid, string reason)
    {
        WorkflowTab? tab = GetTab(wid);
        if (tab is null || tab.Workflow is null) return false;
        // Version-based polling: skip if workflow hasn't mutated since last check.
        // Replaces the old on_mutation callback approach — we can't distinguish
        // topology vs param changes, but refresh_auto_name is cheap enough.
        int ver = tab.Workflow.Version;
        if (_tabVersions.TryGetValue(wid, out int lastVer) && ver == lastVer)
            return false;
        _tabVersions[wid] = ver;
        // TODO[integration]: resolve_managed_workflow_name, infer_name_origin,
        // is_default_birth_name live in oomfi.graph.workflow_naming.
        return false;
    }

    public void RefreshManagedNames(string reason)
    {
        foreach (WorkflowTab tab in _tabs.ToList())
            RefreshAutoName(tab.ID, reason);
    }

    public bool Activate(string? wid)
    {
        if (string.IsNullOrEmpty(wid)) return false;
        WorkflowTab? tab = GetTab(wid);
        if (tab is null) return false;
        string? prevId = _activeId.Length == 0 ? null : _activeId;
        _activeId = wid;
        _outputHistory.SetWorkflowLabel(tab.ID, tab.name);
        _log.TraceTransition("workspace.tab",
            prevId ?? "none", wid);
        if (tab.Workflow is not null)
        {
            _windowset.ActivateEditorTab(
                tab.ID, tab.Workflow,
                _delegate,
                tab.Undoable,
                tab.EditorSession);
        }
        // Poll version-based auto-name on every tab switch — catches
        // mutations that occurred while this tab was inactive.
        RefreshAutoName(wid, "tab_activated");
        return true;
    }

    public void Close(string wid)
    {
        WorkflowTab? tab = GetTab(wid);
        if (tab is null) return;
        bool wasActive = _activeId == wid;
        int prevCount = _tabs.Count;
        _tabVersions.Remove(wid);
        _tabs.RemoveAll(t => t.ID == wid);
        _outputHistory.ClearWorkflow(wid);
        _windowset.CloseEditorTab(wid);
        bool bootstrapBlank = false;
        if (_tabs.Count == 0)
        {
            string name = GenerateNextName();
            Create(name, new WorkflowGraph(_registry),
                birthName: name, nameOrigin: WorkflowNameOrigin.Default);
            bootstrapBlank = true;
        }
        else if (wasActive)
        {
            Activate(_tabs[^1].ID);
        }
        _log.TraceEvent("workspace.tab.closed",
            $"id={wid} was_active={wasActive} before={prevCount} after={_tabs.Count} " +
            $"bootstrap_blank={bootstrapBlank}");
    }

    /// <summary>Create a new untitled workflow tab immediately.</summary>
    public void New()
    {
        string name = GenerateNextName();
        _log.TraceEvent("workspace.tab.new",
            $"name={name} before={_tabs.Count}");
        Create(name, new WorkflowGraph(_registry),
            birthName: name, nameOrigin: WorkflowNameOrigin.Default);
        _notifier?.Push($"New workflow: {name}", 2.0);
    }

    public bool SelectOutputEntry(OutputEntry entry, bool focusWorkflow = false)
    {
        OutputEntry? selected = _outputHistory.SelectHistoryEntry(entry.ID);
        if (selected is null)
        {
            _log.TraceEvent("workspace.output.select",
                $"entry={entry.ID} result=missing");
            return false;
        }
        if (focusWorkflow) Activate(selected.WorkflowId);
        _log.TraceEvent("workspace.output.select",
            $"entry={selected.ID} workflow={selected.WorkflowId} result=selected");
        return true;
    }

    public bool RevealOutputEntry(OutputEntry entry, string target = "bench")
    {
        string openWindow = target == "bench" ? "bench" : "preview";
        _log.TraceEvent("workspace.output.reveal",
            $"entry={entry.ID} target={target} open={openWindow}");
        return RevealHistoryEntry(entry.ID, openWindow);
    }

    public bool RevealHistoryEntry(string? entryId, string? openWindow = null)
    {
        OutputEntry? entry = _outputHistory.SelectHistoryEntry(entryId);
        if (entry is null)
        {
            _log.TraceEvent("workspace.history.reveal",
                $"entry={entryId} open={openWindow} result=missing");
            return false;
        }
        Activate(entry.WorkflowId);
        if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.history.reveal",
            $"entry={entry.ID} workflow={entry.WorkflowId} open={openWindow} result=revealed");
        return true;
    }

    public bool RevealPrompt(string? promptId, string? openWindow = null)
    {
        PromptRun? run = _outputHistory.RunForPrompt(promptId);
        if (run is null)
        {
            _log.TraceEvent("workspace.prompt.reveal",
                $"prompt={promptId} open={openWindow} result=missing");
            return false;
        }
        Activate(run.WorkflowId);
        if (run.outputIds.Count > 0)
        {
            _log.TraceEvent("workspace.prompt.reveal",
                $"prompt={promptId} workflow={run.WorkflowId} open={openWindow} " +
                $"outputs={run.outputIds.Count} result=history_entry");
            return RevealHistoryEntry(run.outputIds[^1], openWindow);
        }
        if (openWindow is not null) _windowset.OpenNamed(openWindow);
        _log.TraceEvent("workspace.prompt.reveal",
            $"prompt={promptId} workflow={run.WorkflowId} open={openWindow} " +
            "result=window_only");
        return true;
    }

    /// <summary>Open the initial tab set once startup dependencies have settled.</summary>
    public void Bootstrap()
    {
        if (_bootstrapped) return;
        _bootstrapped = true;

        if (_startupLoad is not null)
        {
            _startupLoad();
            if (_tabs.Count > 0) return;
        }
        if (Session.Restore()) return;

        string name = GenerateNextName();
        Create(name, new WorkflowGraph(_registry),
            birthName: name, nameOrigin: WorkflowNameOrigin.Default);
        _log.TraceEvent("workspace.session.bootstrap_blank", "tabs=1");
    }
}
