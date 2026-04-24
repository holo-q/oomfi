using Vibekit.Platform.Undo;

namespace Oomfi.Platform;

/// <summary>
/// One open workflow tab.
///
/// <para>
/// Each open workflow lives in its own tab. The tab bundles the graph
/// model, undo wrapper, display name, and save path. The tab ID doubles
/// as the NodeEditorWidget's <c>editor_id</c>, ensuring each tab gets
/// independent editor state (positions, zoom, settings file).
/// </para>
///
/// Direct port of Python <c>oomfi.graph.workflow_tab.WorkflowTab</c>.
/// </summary>
public sealed class WorkflowTab : IWorkflowTab
{
    /// <summary>
    /// Unique tab identifier (uuid4 hex[:8]). Also used as the
    /// NodeEditorWidget <c>editor_id</c> for isolated canvas state.
    /// </summary>
    public string ID { get; set; } = ShortId();

    /// <summary>Display name shown in the tab strip ("Workflow 1", filename, etc.)
    /// Pure data slot — not persisted via WorkflowTab itself (WorkspaceSession
    /// builds WorkflowTabSessionPrefs from these runtime tabs at flush time),
    /// not in the JSON source-gen context, so a field per project convention.</summary>
    public string name = string.Empty;

    /// <summary>Contract-facing display label used to satisfy
    /// <see cref="IWorkflowTab.Label"/>.</summary>
    public string Label => name;

    /// <summary>
    /// Original system-owned untitled name used when managed tabs need to
    /// fall back after their graph no longer matches a naming policy.
    /// Same non-persistent rationale as <see cref="name"/> — field, not property.
    /// </summary>
    public string birthName = string.Empty;

    /// <summary>
    /// Whether the tab label is still system-managed or has been claimed
    /// by an explicit source such as file open/restore.
    /// </summary>
    public WorkflowNameOrigin NameOrigin { get; set; } = WorkflowNameOrigin.Explicit;

    /// <summary>The graph model (ComfyUI workflow).</summary>
    public WorkflowGraph? Workflow { get; set; }

    // TODO[integration]: UndoStack lives in Vibekit.Platform.Undo (sibling worker).
    /// <summary>Undo/redo wrapper around the workflow.</summary>
    public UndoStack? Undoable { get; set; }

    /// <summary>Last save/load path for this tab, or null if unsaved.
    /// Non-persistent runtime slot (WorkspaceSession bundles it into
    /// WorkflowTabSessionPrefs at flush time), so a field per convention.</summary>
    public string? savePath;

    /// <summary>Persisted node editor camera/selection snapshot.</summary>
    public EditorSessionState? EditorSession { get; set; }

    /// <summary>
    /// 8-char hex ID — short enough for display, unique enough for a session.
    /// </summary>
    public static string ShortId() => Guid.NewGuid().ToString("N").Substring(0, 8);
}

/// <summary>Helpers surrounding <see cref="WorkflowTab"/>.</summary>
public static class WorkflowTabTrace
{
    /// <summary>Return a compact, log-friendly summary for one workflow tab.</summary>
    public static Dictionary<string, object?> Fields(WorkflowTab? tab)
    {
        if (tab is null)
        {
            return new Dictionary<string, object?>
            {
                ["tab_id"]             = null,
                ["workflow_id"]        = null,
                ["tab_name"]           = null,
                ["birth_name"]         = null,
                ["name_origin"]        = null,
                ["save_path"]          = null,
                ["has_workflow"]       = false,
                ["has_undoable"]       = false,
                ["has_editor_session"] = false
            };
        }
        return new Dictionary<string, object?>
        {
            ["tab_id"]             = tab.ID,
            ["workflow_id"]        = tab.ID,
            ["tab_name"]           = tab.name,
            ["birth_name"]         = string.IsNullOrEmpty(tab.birthName) ? null : tab.birthName,
            ["name_origin"]        = tab.NameOrigin.ToSerial(),
            ["save_path"]          = tab.savePath,
            ["has_workflow"]       = tab.Workflow is not null,
            ["has_undoable"]       = tab.Undoable is not null,
            ["has_editor_session"] = tab.EditorSession is not null
        };
    }
}
