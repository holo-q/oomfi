namespace Oomfi.Platform;

// /// <summary>
// /// The exact collaborators the shared history UI needs. Keep this surface
// /// narrow: history state comes from <see cref="HistoryRegistry"/>, and all
// /// workflow routing goes through <see cref="IWorkflowWorkspace"/>.
// /// </summary>
// public sealed class HistorySurfaceContext
// {
//     public HistoryRegistry   OutputHistory       { get; }
//     public IWorkflowWorkspace Workspace          { get; }
//     public Func<WorkflowId?>  GetActiveWorkflow { get; }
//
//     public HistorySurfaceContext(
//         HistoryRegistry outputHistory,
//         IWorkflowWorkspace workspace,
//         Func<WorkflowId?> getActiveWorkflow)
//     {
//         OutputHistory       = outputHistory ?? throw new ArgumentNullException(nameof(outputHistory));
//         Workspace           = workspace ?? throw new ArgumentNullException(nameof(workspace));
//         GetActiveWorkflow = getActiveWorkflow ?? throw new ArgumentNullException(nameof(getActiveWorkflow));
//     }
//
//     public IReadOnlyList<OutputEntry> FilteredByWorkflow(WorkflowId workflow) =>
//         OutputHistory.EntriesForWorkflow(workflow);
// }

// TODO this entire thing needs to be turned into an instance class; it's basically the context object above... every method takes the same arg
public class HistoryUI
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.history.surface");

    private readonly Dictionary<string, string> _lastScopeBySurface        = new();
    private readonly Dictionary<string, string> _lastPresentationBySurface = new();

    public readonly IReadOnlyList<string> SCOPES        = ["global", "workflow"];
    public readonly IReadOnlyList<string> PRESENTATIONS = ["table", "strip"];
    public readonly IReadOnlyList<(string Name, string Label)> ACTIONS =
    [
        ("select_output", "Select output"),
        ("show_on_bench", "Show on Bench"),
        ("show_on_preview", "Show on Preview"),
        ("focus_workflow", "Focus workflow"),
        ("noop", "Do nothing")
    ];

    public const float STRIP_THUMB_H = 88.0f;
    public const float TABLE_THUMB_H = 40.0f;

    public IReadOnlyList<NodeOutput> QueryEntries(string scope)
    {
        WorkflowId? workflow = scope == "workflow" ? ctx.GetActiveWorkflow() : null;
        return workflow is not { } workflowId
            ? ctx.OutputHistory.Entries
            : ctx.FilteredByWorkflow(workflowId);
    }

    public void GUI_Toolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation) =>
        GUI_Toolbar(currentScope, currentPresentation, onScope, onPresentation, "history_toolbar");

    public void GUI_Toolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation,
        string surfaceId)
    {
        if (!_lastScopeBySurface.TryGetValue(surfaceId, out string? prevScope) || prevScope != currentScope)
        {
            _log.TraceTransition("history.toolbar.scope", prevScope ?? "<none>", currentScope);
            _lastScopeBySurface[surfaceId] = currentScope;
        }

        int scopeIdx = IndexOf(SCOPES, currentScope);
        ImGui.SetNextItemWidth(120.0f);
        if (ImGui.Combo("Scope", ref scopeIdx, ["Global", "Workflow"], SCOPES.Count))
            onScope(SCOPES[Math.Clamp(scopeIdx, 0, SCOPES.Count - 1)]);

        ImGui.SameLine();
        if (!_lastPresentationBySurface.TryGetValue(surfaceId, out string? prevPresentation)
            || prevPresentation != currentPresentation)
        {
            _log.TraceTransition("history.toolbar.presentation", prevPresentation ?? "<none>", currentPresentation);
            _lastPresentationBySurface[surfaceId] = currentPresentation;
        }

        int presentationIdx = IndexOf(PRESENTATIONS, currentPresentation);
        ImGui.SetNextItemWidth(130.0f);
        if (ImGui.Combo("Presentation", ref presentationIdx, ["Table", "Strip"], PRESENTATIONS.Count))
            onPresentation(PRESENTATIONS[Math.Clamp(presentationIdx, 0, PRESENTATIONS.Count - 1)]);
    }

    public void GUI(
        string surfaceId,
        string scope,
        string presentation,
        string primaryAction,
        string shiftAction,
        string emptyMessage,
        Action<string>? onFallbackAction)
    {
        IReadOnlyList<NodeOutput> entries = QueryEntries(scope);
        if (entries.Count == 0)
        {
            ImGui.TextDisabled(emptyMessage);
            return;
        }
        if (presentation == "strip")
        {
            GUI_Strip(surfaceId, entries, scope, primaryAction, shiftAction);
            return;
        }
        GUI_Table(surfaceId, entries, scope, primaryAction, shiftAction, onFallbackAction);
    }

    private void GUI_Strip(
        string surfaceId,
        IReadOnlyList<NodeOutput> entries,
        string scope,
        string primaryAction,
        string shiftAction)
    {
        NodeOutput? selected   = GetSelectedHistoryEntry(scope, entries);
        string?      selectedId = selected?.output;

        ImGui.BeginChild($"{surfaceId}_strip", new Vec2(0, 0));
        for (int i = 0; i < entries.Count; i++)
        {
            NodeOutput entry = entries[i];
            if (entry.texture.IsNone || entry.height <= 0) continue;
            if (i > 0) ImGui.SameLine();
            float thumbW     = STRIP_THUMB_H * (entry.width / Math.Max(1.0f, entry.height));
            bool  isSelected = selectedId == entry.output;
            if (isSelected) ImGui.PushStyleColor(ImGuiCol.Button, new Vec4(1.0f, 1.0f, 1.0f, 0.18f));
            if (ImGui.ImageButton(
                    $"##{surfaceId}_strip_{entry.output}",
                    entry.texture.Ptr,
                    new Vec2(thumbW, STRIP_THUMB_H)))
                DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (isSelected) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(ctx, entry));
            GUI_EntryContext(ctx, surfaceId, entry);
        }
        ImGui.EndChild();
    }

    private void GUI_Table(
        string surfaceId,
        IReadOnlyList<NodeOutput> entries,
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

        NodeOutput? selected   = GetSelectedHistoryEntry(ctx, scope, entries);
        string?      selectedId = selected?.output;

        for (int i = 0; i < entries.Count; i++)
        {
            NodeOutput entry         = entries[i];
            string      entryId       = entry.output;
            string      workflow      = entry.workflow;
            string?     prompt        = entry.prompt;
            string      workflowLabel = GetWorkspaceLabel(workflow);
            string promptLabel = string.IsNullOrEmpty(prompt)
                ? "-"
                : prompt[..Math.Min(10, prompt.Length)];
            string whenLabel = _FormatAge(entry.createdAt);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (!entry.texture.IsNone && entry.height > 0)
            {
                float thumbW = TABLE_THUMB_H * (entry.width / Math.Max(1.0f, entry.height));
                if (ImGui.ImageButton(
                        $"##{surfaceId}_thumb_{entryId}",
                        entry.texture.Ptr,
                        new Vec2(Math.Min(64.0f, thumbW), TABLE_THUMB_H)))
                    DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            } else
            {
                ImGui.TextDisabled("n/a");
            }
            GUI_EntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            string rowLabel                              = entry.filename;
            if (string.IsNullOrEmpty(rowLabel)) rowLabel = $"{entry.width}x{entry.height}";
            if (ImGui.Selectable(rowLabel, selectedId == entryId, ImGuiSelectableFlags.SpanAllColumns))
                DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(ctx, entry));
            GUI_EntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"{workflowLabel}##{surfaceId}_wf_{entryId}"))
            {
                TraceEntryAction(surfaceId, "workflow_column", "focus_workflow", entry);
                FocusWorkflow(ctx, entry.workflow);
            }
            GUI_EntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            if (!string.IsNullOrEmpty(prompt))
            {
                if (ImGui.SmallButton($"{promptLabel}##{surfaceId}_prompt_{entryId}"))
                {
                    TraceEntryAction(surfaceId, "prompt_column", "select_output", entry);
                    DispatchEntryAction(ctx, entry, "select_output", "noop", surfaceId, "prompt_column");
                }
            } else
            {
                ImGui.TextDisabled("-");
            }
            if (!string.IsNullOrEmpty(prompt)
                && onFallbackAction is not null
                && ImGui.BeginPopupContextItem())
            {
                if (ImGui.MenuItem("Delete server history entry"))
                {
                    TraceEntryAction(surfaceId, "context_menu", "remove_server_entry", entry);
                    onFallbackAction(prompt);
                }
                ImGui.EndPopup();
            }

            ImGui.TableNextColumn();
            ImGui.TextDisabled(whenLabel);
        }

        ImGui.EndTable();
    }

    private void GUI_EntryContext(string surfaceId, NodeOutput entry)
    {
        if (!ImGui.BeginPopupContextItem($"##{surfaceId}_ctx_{entry.output}")) return;
        if (ImGui.MenuItem("Select output"))
        {
            TraceEntryAction(surfaceId, "context_menu", "select_output", entry);
            Workspace.SelectOutputEntry(entry, true);
        }
        if (ImGui.MenuItem("Show on Bench"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_bench", entry);
            Workspace.RevealOutputEntry(entry, "bench");
        }
        if (ImGui.MenuItem("Show on Preview"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_preview", entry);
            Workspace.RevealOutputEntry(entry, "preview");
        }
        if (ImGui.MenuItem("Focus workflow"))
        {
            TraceEntryAction(surfaceId, "context_menu", "focus_workflow", entry);
            FocusWorkflow(ctx, entry.workflow);
        }
        ImGui.EndPopup();
    }

    private void DispatchEntryAction(
        NodeOutput entry,
        string primaryAction,
        string shiftAction,
        string surfaceId,
        string source)
    {
        bool   shifted = ImGui.GetIO().KeyShift;
        string action  = shifted ? shiftAction : primaryAction;
        TraceEntryAction(surfaceId, source, action, entry, shifted);
        if (action == "select_output")
            Workspace.SelectOutputEntry(entry, true);
        else if (action == "show_on_bench")
            Workspace.RevealOutputEntry(entry, "bench");
        else if (action == "show_on_preview")
            Workspace.RevealOutputEntry(entry, "preview");
        else if (action == "focus_workflow")
            FocusWorkflow(ctx, entry.workflow);
    }

    private void TraceEntryAction(
        string surfaceId,
        string source,
        string action,
        NodeOutput entry,
        bool? shifted = null)
    {
        string detail =
            $"surface_id={surfaceId} source={source} action={action} "
            + $"output={entry.output} workflow={entry.workflow} "
            + $"prompt={entry.prompt} node={entry.node}";
        if (shifted is not null) detail += $" shifted={shifted.Value}";
        _log.TraceEvent("history.entry.action", detail);
    }

    private NodeOutput? GetSelectedHistoryEntry(
        string scope,
        IReadOnlyList<NodeOutput> entries)
    {
        NodeOutput? selected = ctx.OutputHistory.GetSelectedHistoryEntry();
        if (scope != "workflow") return selected;
        return entries.FirstOrDefault(entry => selected is not null && entry.output == selected.output)
               ?? entries.FirstOrDefault();
    }

    private string FormatEntryTooltip(NodeOutput entry)
    {
        string  workflowLabel = GetWorkspaceLabel(ctx, entry.workflow);
        string? prompt        = entry.prompt;
        string promptLabel = string.IsNullOrEmpty(prompt)
            ? "-"
            : prompt[..Math.Min(12, prompt.Length)];
        string filename                              = entry.filename;
        if (string.IsNullOrEmpty(filename)) filename = "output";
        return $"{filename}\n{workflowLabel}\nPrompt {promptLabel}";
    }

    private string _FormatAge(double createdAt)
    {
        double delta = Math.Max(0.0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - createdAt);
        if (delta < 60.0) return $"{(int)delta}s";
        if (delta < 3600.0) return $"{(int)(delta / 60.0)}m";
        if (delta < 86400.0) return $"{(int)(delta / 3600.0)}h";
        return $"{(int)Math.Floor(delta / 86400.0)}d";
    }

    private string GetWorkspaceLabel(WorkflowId? workflow) =>
        workflow is not { } workflowId ? "<none>" : Workspace[workflowId]?.Name ?? "<missing>";

    private void FocusWorkflow(WorkflowId? workflow)
    {
        WorkspaceTab? tab = workflow is not { } workflowId ? null : Workspace[workflowId];
        if (tab is not null)
            Workspace.Activate(tab);
    }

    private int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (int i = 0; i < values.Count; i++)
            if (values[i] == value)
                return i;
        return 0;
    }
}
