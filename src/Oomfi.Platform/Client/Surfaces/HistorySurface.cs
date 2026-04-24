namespace Oomfi.Platform;

/// <summary>
/// The exact collaborators the history surface functions need. Replaces the
/// "app as backpack" anti-pattern: inject only what this surface actually
/// uses instead of threading the entire app shell through every call.
///
/// <para>The context also owns a per-surface filtered-entries cache. The
/// History window draws every frame and used to run
/// <c>Entries.Where(e => e.WorkflowId == id).ToList()</c> per frame in
/// workflow scope. We cache on <c>(version, workflowId)</c>: the
/// <see cref="IOutputHistorySurface.Version"/> advances on any mutation,
/// so changing the workflow filter or adding/removing outputs rebuilds
/// the snapshot exactly once.</para>
/// </summary>
public sealed class HistorySurfaceContext
{
    public IOutputHistorySurface OutputHistory    { get; }
    public IWorkflowWorkspace    Workspace        { get; }
    public Func<string?>         ActiveWorkflowId { get; }

    // Cached filtered snapshot. Keyed by (version, workflowId); either side
    // drifting invalidates. Reused reference across frames so consumers
    // don't re-allocate.
    private readonly List<OutputEntry> _filtered        = [];
    private          int               _filteredVersion = -1;
    private          string?           _filteredWorkflowId;

    public HistorySurfaceContext(
        IOutputHistorySurface outputHistory,
        IWorkflowWorkspace workspace,
        Func<string?> activeWorkflowId)
    {
        OutputHistory    = outputHistory ?? throw new ArgumentNullException(nameof(outputHistory));
        Workspace        = workspace ?? throw new ArgumentNullException(nameof(workspace));
        ActiveWorkflowId = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
    }

    /// <summary>
    /// Return the cached filter for <paramref name="workflowId"/>, rebuilding
    /// only if the history version moved or the workflow key changed.
    /// </summary>
    internal IReadOnlyList<OutputEntry> FilteredByWorkflow(string workflowId)
    {
        int version = OutputHistory.Version;
        if (version == _filteredVersion && workflowId == _filteredWorkflowId)
            return _filtered;

        _filtered.Clear();
        IReadOnlyList<OutputEntry> source = OutputHistory.Entries;
        for (int i = 0; i < source.Count; i++)
        {
            OutputEntry entry = source[i];
            if (entry.WorkflowId == workflowId) _filtered.Add(entry);
        }
        _filteredVersion    = version;
        _filteredWorkflowId = workflowId;
        return _filtered;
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
/// </summary>
public static class HistorySurface
{
    private static readonly TraceLogger                log                     = TraceLogger.Get("oomfi.history.surface");
    private static readonly Dictionary<string, string> lastScopeBySurface        = new();
    private static readonly Dictionary<string, string> lastPresentationBySurface = new();

    public static readonly IReadOnlyList<string> SCOPES        = ["global", "workflow"];
    public static readonly IReadOnlyList<string> PRESENTATIONS = ["table", "strip"];
    public static readonly IReadOnlyList<(string Name, string Label)> ACTIONS =
    [
        ("select_output", "Select output"),
        ("show_on_bench", "Show on Bench"),
        ("show_on_preview", "Show on Preview"),
        ("focus_workflow", "Focus workflow"),
        ("noop", "Do nothing")
    ];

    public const float STRIP_THUMB_H = 88.0f;
    public const float TABLE_THUMB_H = 40.0f;

    public static IReadOnlyList<OutputEntry> QueryEntries(HistorySurfaceContext ctx, string scope)
    {
        string? workflowId = scope == "workflow" ? ctx.ActiveWorkflowId() : null;
        return string.IsNullOrEmpty(workflowId)
            ? ctx.OutputHistory.Entries
            : ctx.FilteredByWorkflow(workflowId);
    }

    public static void GuiToolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation) =>
        GuiToolbar(currentScope, currentPresentation, onScope, onPresentation, "history_toolbar");

    public static void GuiToolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation,
        string surfaceId)
    {
        if (!lastScopeBySurface.TryGetValue(surfaceId, out string? prevScope) || prevScope != currentScope)
        {
            log.TraceTransition("history.toolbar.scope", prevScope ?? "<none>", currentScope);
            lastScopeBySurface[surfaceId] = currentScope;
        }

        int scopeIdx = IndexOf(SCOPES, currentScope);
        ImGui.SetNextItemWidth(120.0f);
        if (ImGui.Combo("Scope", ref scopeIdx, ["Global", "Workflow"], SCOPES.Count))
            onScope(SCOPES[Math.Clamp(scopeIdx, 0, SCOPES.Count - 1)]);

        ImGui.SameLine();
        if (!lastPresentationBySurface.TryGetValue(surfaceId, out string? prevPresentation)
            || prevPresentation != currentPresentation)
        {
            log.TraceTransition("history.toolbar.presentation", prevPresentation ?? "<none>", currentPresentation);
            lastPresentationBySurface[surfaceId] = currentPresentation;
        }

        int presentationIdx = IndexOf(PRESENTATIONS, currentPresentation);
        ImGui.SetNextItemWidth(130.0f);
        if (ImGui.Combo("Presentation", ref presentationIdx, ["Table", "Strip"], PRESENTATIONS.Count))
            onPresentation(PRESENTATIONS[Math.Clamp(presentationIdx, 0, PRESENTATIONS.Count - 1)]);
    }

    public static void GUI(
        HistorySurfaceContext ctx,
        string surfaceId,
        string scope,
        string presentation,
        string primaryAction,
        string shiftAction,
        string emptyMessage,
        Action<string>? onFallbackAction)
    {
        IReadOnlyList<OutputEntry> entries = QueryEntries(ctx, scope);
        if (entries.Count == 0)
        {
            ImGui.TextDisabled(emptyMessage);
            return;
        }
        if (presentation == "strip")
        {
            GuiStrip(ctx, surfaceId, entries, scope, primaryAction, shiftAction);
            return;
        }
        GuiTable(ctx, surfaceId, entries, scope, primaryAction, shiftAction, onFallbackAction);
    }

    private static void GuiStrip(
        HistorySurfaceContext ctx,
        string surfaceId,
        IReadOnlyList<OutputEntry> entries,
        string scope,
        string primaryAction,
        string shiftAction)
    {
        OutputEntry? selected   = GetSelectedHistoryEntry(ctx, scope, entries);
        string?      selectedId = selected?.ID;

        ImGui.BeginChild($"{surfaceId}_strip", new Vec2(0, 0));
        for (int i = 0; i < entries.Count; i++)
        {
            OutputEntry entry = entries[i];
            if (entry.TextureId == 0 || entry.Height <= 0) continue;
            if (i > 0) ImGui.SameLine();
            float thumbW     = STRIP_THUMB_H * (entry.Width / Math.Max(1.0f, entry.Height));
            bool isSelected = selectedId == entry.ID;
            if (isSelected) ImGui.PushStyleColor(ImGuiCol.Button, new Vec4(1.0f, 1.0f, 1.0f, 0.18f));
            if (ImGui.ImageButton(
                    $"##{surfaceId}_strip_{entry.ID}",
                    new IntPtr(entry.TextureId),
                    new Vec2(thumbW, STRIP_THUMB_H)))
                DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (isSelected) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(ctx, entry));
            GuiEntryContext(ctx, surfaceId, entry);
        }
        ImGui.EndChild();
    }

    private static void GuiTable(
        HistorySurfaceContext ctx,
        string surfaceId,
        IReadOnlyList<OutputEntry> entries,
        string scope,
        string primaryAction,
        string shiftAction,
        Action<string>? onFallbackAction)
    {
        const ImGuiTableFlags FLAGS =
            ImGuiTableFlags.RowBg
            | ImGuiTableFlags.BordersInnerH
            | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable($"{surfaceId}_table", 5, FLAGS, new Vec2(0, 0))) return;

        ImGui.TableSetupColumn("Thumb", ImGuiTableColumnFlags.WidthFixed, 56.0f);
        ImGui.TableSetupColumn("Output");
        ImGui.TableSetupColumn("Workflow");
        ImGui.TableSetupColumn("Prompt");
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 88.0f);
        ImGui.TableHeadersRow();

        OutputEntry? selected   = GetSelectedHistoryEntry(ctx, scope, entries);
        string?      selectedId = selected?.ID;

        for (int i = 0; i < entries.Count; i++)
        {
            OutputEntry entry         = entries[i];
            string      entryId       = entry.ID;
            string      workflowId    = entry.WorkflowId;
            string?     promptId      = entry.PromptId;
            string         workflowLabel = WorkspaceLabel(ctx, workflowId);
            string promptLabel = string.IsNullOrEmpty(promptId)
                ? "-"
                : promptId[..Math.Min(10, promptId.Length)];
            string whenLabel = FormatAge(entry.CreatedAt);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (entry.TextureId != 0 && entry.Height > 0)
            {
                float thumbW = TABLE_THUMB_H * (entry.Width / Math.Max(1.0f, entry.Height));
                if (ImGui.ImageButton(
                        $"##{surfaceId}_thumb_{entryId}",
                        new IntPtr(entry.TextureId),
                        new Vec2(Math.Min(64.0f, thumbW), TABLE_THUMB_H)))
                    DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            }
            else
            {
                ImGui.TextDisabled("n/a");
            }
            GuiEntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            string rowLabel                                 = entry.Filename;
            if (string.IsNullOrEmpty(rowLabel)) rowLabel = $"{entry.Width}x{entry.Height}";
            if (ImGui.Selectable(rowLabel, selectedId == entryId, ImGuiSelectableFlags.SpanAllColumns))
                DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(ctx, entry));
            GuiEntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"{workflowLabel}##{surfaceId}_wf_{entryId}"))
            {
                TraceEntryAction(surfaceId, "workflow_column", "focus_workflow", entry);
                FocusWorkflow(ctx, entry.WorkflowId);
            }
            GuiEntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            if (!string.IsNullOrEmpty(promptId))
            {
                if (ImGui.SmallButton($"{promptLabel}##{surfaceId}_prompt_{entryId}"))
                {
                    TraceEntryAction(surfaceId, "prompt_column", "select_output", entry);
                    DispatchEntryAction(ctx, entry, "select_output", "noop", surfaceId, "prompt_column");
                }
            }
            else
            {
                ImGui.TextDisabled("-");
            }
            if (!string.IsNullOrEmpty(promptId)
                && onFallbackAction is not null
                && ImGui.BeginPopupContextItem())
            {
                if (ImGui.MenuItem("Delete server history entry"))
                {
                    TraceEntryAction(surfaceId, "context_menu", "remove_server_entry", entry);
                    onFallbackAction(promptId);
                }
                ImGui.EndPopup();
            }

            ImGui.TableNextColumn();
            ImGui.TextDisabled(whenLabel);
        }

        ImGui.EndTable();
    }

    private static void GuiEntryContext(HistorySurfaceContext ctx, string surfaceId, OutputEntry entry)
    {
        if (!ImGui.BeginPopupContextItem($"##{surfaceId}_ctx_{entry.ID}")) return;
        if (ImGui.MenuItem("Select output"))
        {
            TraceEntryAction(surfaceId, "context_menu", "select_output", entry);
            ctx.Workspace.SelectOutputEntry(entry, true);
        }
        if (ImGui.MenuItem("Show on Bench"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_bench", entry);
            ctx.Workspace.RevealOutputEntry(entry, "bench");
        }
        if (ImGui.MenuItem("Show on Preview"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_preview", entry);
            ctx.Workspace.RevealOutputEntry(entry, "preview");
        }
        if (ImGui.MenuItem("Focus workflow"))
        {
            TraceEntryAction(surfaceId, "context_menu", "focus_workflow", entry);
            FocusWorkflow(ctx, entry.WorkflowId);
        }
        ImGui.EndPopup();
    }

    private static void DispatchEntryAction(
        HistorySurfaceContext ctx,
        OutputEntry entry,
        string primaryAction,
        string shiftAction,
        string surfaceId,
        string source)
    {
        bool shifted = ImGui.GetIO().KeyShift;
        string action  = shifted ? shiftAction : primaryAction;
        TraceEntryAction(surfaceId, source, action, entry, shifted);
        if (action == "select_output")
            ctx.Workspace.SelectOutputEntry(entry, true);
        else if (action == "show_on_bench")
            ctx.Workspace.RevealOutputEntry(entry, "bench");
        else if (action == "show_on_preview")
            ctx.Workspace.RevealOutputEntry(entry, "preview");
        else if (action == "focus_workflow")
            FocusWorkflow(ctx, entry.WorkflowId);
    }

    private static void TraceEntryAction(
        string surfaceId,
        string source,
        string action,
        OutputEntry entry,
        bool? shifted = null)
    {
        string detail =
            $"surface_id={surfaceId} source={source} action={action} "
            + $"entry_id={entry.ID} workflow_id={entry.WorkflowId} "
            + $"prompt_id={entry.PromptId} node_id={entry.NodeId}";
        if (shifted is not null) detail += $" shifted={shifted.Value}";
        log.TraceEvent("history.entry.action", detail);
    }

    private static OutputEntry? GetSelectedHistoryEntry(
        HistorySurfaceContext ctx,
        string scope,
        IReadOnlyList<OutputEntry> entries)
    {
        OutputEntry? selected = ctx.OutputHistory.Selected;
        if (scope != "workflow") return selected;
        return entries.FirstOrDefault(entry => selected is not null && entry.ID == selected.ID)
               ?? entries.FirstOrDefault();
    }

    private static string FormatEntryTooltip(HistorySurfaceContext ctx, OutputEntry entry)
    {
        string  workflowLabel = WorkspaceLabel(ctx, entry.WorkflowId);
        string? promptId      = entry.PromptId;
        string promptLabel = string.IsNullOrEmpty(promptId)
            ? "-"
            : promptId[..Math.Min(12, promptId.Length)];
        string filename                                 = entry.Filename;
        if (string.IsNullOrEmpty(filename)) filename = "output";
        return $"{filename}\n{workflowLabel}\nPrompt {promptLabel}";
    }

    private static string FormatAge(double createdAt)
    {
        double delta = Math.Max(0.0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - createdAt);
        if (delta < 60.0) return $"{(int)delta}s";
        if (delta < 3600.0) return $"{(int)(delta / 60.0)}m";
        if (delta < 86400.0) return $"{(int)(delta / 3600.0)}h";
        return $"{(int)Math.Floor(delta / 86400.0)}d";
    }

    private static string WorkspaceLabel(HistorySurfaceContext ctx, string? workflowId) =>
        ctx.Workspace.LabelFor(workflowId);

    private static void FocusWorkflow(HistorySurfaceContext ctx, string? workflowId)
    {
        IWorkflowTab? tab = ctx.Workspace.FindById(workflowId);
        if (tab is not null) ctx.Workspace.Activate(tab);
    }

    private static int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (int i = 0; i < values.Count; i++)
            if (values[i] == value)
                return i;
        return 0;
    }
}
