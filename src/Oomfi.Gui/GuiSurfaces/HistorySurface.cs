namespace Oomfi.Gui.GuiSurfaces;

/// <summary>
/// The exact collaborators the history surface functions need. Replaces the
/// "app as backpack" anti-pattern: inject only what this surface actually
/// uses instead of threading the entire app shell through every call.
///
/// TODO[integration]: WorkflowOutputHistory (W14), AppWorkspace (W14).
/// </summary>
public sealed class HistorySurfaceContext
{
    public object OutputHistory { get; }
    public object Workspace { get; }
    public Func<string?> ActiveWorkflowId { get; }

    public HistorySurfaceContext(object outputHistory, object workspace, Func<string?> activeWorkflowId)
    {
        OutputHistory = outputHistory;
        Workspace = workspace;
        ActiveWorkflowId = activeWorkflowId;
    }
}

/// <summary>
/// Shared output-history UI used by History and Gallery surfaces.
///
/// The same output timeline now needs to serve a few different shells:
///   - a dockable, global-first history window
///   - the Bench-adjacent history panel
///   - Gallery's history mode for image-first browsing
///
/// Keep the query/action logic in one place so these surfaces stay aligned.
/// Decoupled from OomfiApp: functions accept a <see cref="HistorySurfaceContext"/>
/// that bundles the narrow collaborators (output history, workspace, active
/// workflow id) instead of rummaging through the app shell. Callers
/// construct the context once and thread it through — see HistoryWindow
/// and GalleryWindow.
/// </summary>
public static class HistorySurface
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.history.surface");

    public static readonly IReadOnlyList<string> Scopes = ["global", "workflow"];
    public static readonly IReadOnlyList<string> Presentations = ["table", "strip"];
    public static readonly IReadOnlyList<(string Name, string Label)> Actions =
    [
        ("select_output", "Select output"),
        ("show_on_bench", "Show on Bench"),
        ("show_on_preview", "Show on Preview"),
        ("focus_workflow", "Focus workflow"),
        ("noop", "Do nothing"),
    ];

    public const float StripThumbH = 88.0f;
    public const float TableThumbH = 40.0f;

    /// <summary>Query the history entries under the given scope (global or workflow).</summary>
    public static IReadOnlyList<object> QueryEntries(HistorySurfaceContext ctx, string scope)
    {
        _ = (ctx, scope);
        return []; // TODO[integration]: OutputHistory.get_history_entries(workflow_id=...)
    }

    /// <summary>Render the history toolbar (scope + presentation switchers).</summary>
    public static void GuiToolbar(
        string currentScope, string currentPresentation,
        Action<string> onScope, Action<string> onPresentation)
    {
        // TODO[integration]: combo + button row.
    }

    /// <summary>
    /// Render the history surface body: table or strip presentation of
    /// output-history entries, keyed to the selected scope. Click/shift-click
    /// map to configurable actions (select/bench/preview/focus).
    /// </summary>
    public static void Gui(
        HistorySurfaceContext ctx,
        string surfaceId,
        string scope,
        string presentation,
        string primaryAction,
        string shiftAction,
        string emptyMessage,
        Action<string>? onFallbackAction)
    {
        // TODO[integration]: full port of gui_history_surface (~393 lines).
        ImGui.TextDisabled(emptyMessage);
    }
}
