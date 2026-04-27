using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;

using Vibekit.Core.Render;

namespace Oomfi.Widgets;

/// <summary>
/// The exact collaborators the shared history UI needs. Keep this surface
/// narrow: workflow-local artifact state lives on WorkflowTab, and all
/// selection flows through the live <see cref="OomfiWorkspace"/>, while media
/// reveal is an app-owned callback so target windows belong to the app shell.
/// Texture lookup is an injected media-cache read so workspace does not expose
/// renderer-owned image state.
/// </summary>
/// <remarks>
/// Bundling these into a context object keeps <see cref="HistoryUI"/> a
/// pure surface — every method shares the same collaborators, so passing them
/// individually is just noise. The active-workflow accessor is a
/// <see cref="Func{TResult}"/> because the surface re-queries it every
/// frame; capturing a stale value would silently drift.
/// </remarks>
public sealed class HistorySurfaceContext
{
    public OomfiWorkspace                   Workspace           { get; }
    public Func<WorkflowId?>                GetActiveWorkflow   { get; }
    public Func<ArtifactId, TextureRef?>    GetArtifactTexture  { get; }
    public Func<ImageArtifact, string, bool> RevealArtifactEntry { get; }

    public HistorySurfaceContext(
        OomfiWorkspace workspace,
        Func<WorkflowId?> getActiveWorkflow,
        Func<ArtifactId, TextureRef?> getArtifactTexture,
        Func<ImageArtifact, string, bool> revealArtifactEntry)
    {
        Workspace           = workspace            ?? throw new ArgumentNullException(nameof(workspace));
        GetActiveWorkflow   = getActiveWorkflow    ?? throw new ArgumentNullException(nameof(getActiveWorkflow));
        GetArtifactTexture  = getArtifactTexture   ?? throw new ArgumentNullException(nameof(getArtifactTexture));
        RevealArtifactEntry = revealArtifactEntry  ?? throw new ArgumentNullException(nameof(revealArtifactEntry));
    }

    public IReadOnlyList<ImageArtifact> FilteredByWorkflow(WorkflowId workflow) =>
        Workspace.GetEntriesForWorkflow(workflow);
}

/// <summary>
/// Shared history surface — same widget rendered inside the bench, the
/// preview window, and any other panel that wants the workflow artifact
/// timeline. State (last scope/presentation per surface) is per-instance
/// so multiple surfaces don't fight each other.
/// </summary>
public class HistoryUI
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.history.surface");

    private readonly HistorySurfaceContext        _ctx;
    private readonly Dictionary<string, string>   _lastScopeBySurface        = new();
    private readonly Dictionary<string, string>   _lastPresentationBySurface = new();

    public const string SelectArtifactAction = "select_artifact";

    private const string LegacySelectOutputAction = "select_output";

    // Constant choice tables — shared across all surfaces, not per-instance
    // state. Static so HistoryWindow can hoist label arrays at class init
    // without needing an instance handle just to read invariants.
    public static readonly IReadOnlyList<string> SCOPES        = ["global", "workflow"];
    public static readonly IReadOnlyList<string> PRESENTATIONS = ["table", "strip"];
    public static readonly IReadOnlyList<(string Name, string Label)> ACTIONS =
    [
        (SelectArtifactAction, "Select artifact"),
        ("show_on_bench", "Show on Bench"),
        ("show_on_preview", "Show on Preview"),
        ("focus_workflow", "Focus workflow"),
        ("noop", "Do nothing")
    ];

    public const float STRIP_THUMB_H = 88.0f;
    public const float TABLE_THUMB_H = 40.0f;

    public HistoryUI(HistorySurfaceContext ctx)
    {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
    }

    public IReadOnlyList<ImageArtifact> QueryEntries(string scope)
    {
        WorkflowId? workflow = scope == "workflow" ? _ctx.GetActiveWorkflow() : null;
        return workflow is not { } workflowId
            ? _ctx.Workspace.GetArtifacts()
            : _ctx.FilteredByWorkflow(workflowId);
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
        IReadOnlyList<ImageArtifact> entries = QueryEntries(scope);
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
        IReadOnlyList<ImageArtifact> entries,
        string scope,
        string primaryAction,
        string shiftAction)
    {
        ImageArtifact? selected   = GetSelectedHistoryEntry(scope, entries);
        string?     selectedId = selected?.artifact;

        ImGui.BeginChild($"{surfaceId}_strip", new Vec2(0, 0));
        for (int i = 0; i < entries.Count; i++)
        {
            ImageArtifact entry = entries[i];
            if (_ctx.GetArtifactTexture(entry.artifact) is not { IsDisposed: false } texture ||
                entry.height <= 0)
                continue;
            if (i > 0) ImGui.SameLine();
            float thumbW     = STRIP_THUMB_H * (entry.width / Math.Max(1.0f, entry.height));
            bool  isSelected = selectedId == entry.artifact;
            if (isSelected) ImGui.PushStyleColor(ImGuiCol.Button, new Vec4(1.0f, 1.0f, 1.0f, 0.18f));
            if (ImGui.ImageButton(
                    $"##{surfaceId}_strip_{entry.artifact}",
                    texture.ImGuiId,
                    new Vec2(thumbW, STRIP_THUMB_H)))
                DispatchEntryAction(entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (isSelected) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(entry));
            GUI_EntryContext(surfaceId, entry);
        }
        ImGui.EndChild();
    }

    private void GUI_Table(
        string surfaceId,
        IReadOnlyList<ImageArtifact> entries,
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
        ImGui.TableSetupColumn("Artifact");
        ImGui.TableSetupColumn("Workflow");
        ImGui.TableSetupColumn("Prompt");
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 88.0f);
        ImGui.TableHeadersRow();

        ImageArtifact? selected   = GetSelectedHistoryEntry(scope, entries);
        string?     selectedId = selected?.artifact;

        for (int i = 0; i < entries.Count; i++)
        {
            ImageArtifact entry         = entries[i];
            string     entryId       = entry.artifact;
            string     workflow      = entry.workflow;
            string?    prompt        = entry.prompt;
            string     workflowLabel = GetWorkspaceLabel(WorkflowId.FromNullable(workflow));
            string promptLabel = string.IsNullOrEmpty(prompt)
                ? "-"
                : prompt[..Math.Min(10, prompt.Length)];
            string whenLabel = _FormatAge(entry.createdAt);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (_ctx.GetArtifactTexture(entry.artifact) is { IsDisposed: false } texture &&
                entry.height > 0)
            {
                float thumbW = TABLE_THUMB_H * (entry.width / Math.Max(1.0f, entry.height));
                if (ImGui.ImageButton(
                        $"##{surfaceId}_thumb_{entryId}",
                        texture.ImGuiId,
                        new Vec2(Math.Min(64.0f, thumbW), TABLE_THUMB_H)))
                    DispatchEntryAction(entry, primaryAction, shiftAction, surfaceId, "primary_click");
            } else
            {
                ImGui.TextDisabled("n/a");
            }
            GUI_EntryContext(surfaceId, entry);

            ImGui.TableNextColumn();
            string rowLabel                              = entry.filename;
            if (string.IsNullOrEmpty(rowLabel)) rowLabel = $"{entry.width}x{entry.height}";
            if (ImGui.Selectable(rowLabel, selectedId == entryId, ImGuiSelectableFlags.SpanAllColumns))
                DispatchEntryAction(entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(entry));
            GUI_EntryContext(surfaceId, entry);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"{workflowLabel}##{surfaceId}_wf_{entryId}"))
            {
                TraceEntryAction(surfaceId, "workflow_column", "focus_workflow", entry);
                FocusWorkflow(entry.workflow);
            }
            GUI_EntryContext(surfaceId, entry);

            ImGui.TableNextColumn();
            if (!string.IsNullOrEmpty(prompt))
            {
                if (ImGui.SmallButton($"{promptLabel}##{surfaceId}_prompt_{entryId}"))
                {
                    TraceEntryAction(surfaceId, "prompt_column", SelectArtifactAction, entry);
                    DispatchEntryAction(entry, SelectArtifactAction, "noop", surfaceId, "prompt_column");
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

    private void GUI_EntryContext(string surfaceId, ImageArtifact entry)
    {
        if (!ImGui.BeginPopupContextItem($"##{surfaceId}_ctx_{entry.artifact}")) return;
        if (ImGui.MenuItem("Select artifact"))
        {
            TraceEntryAction(surfaceId, "context_menu", SelectArtifactAction, entry);
            _ctx.Workspace.SelectArtifactEntry(entry, true);
        }
        if (ImGui.MenuItem("Show on Bench"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_bench", entry);
            _ctx.RevealArtifactEntry(entry, "bench");
        }
        if (ImGui.MenuItem("Show on Preview"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_preview", entry);
            _ctx.RevealArtifactEntry(entry, "preview");
        }
        if (ImGui.MenuItem("Focus workflow"))
        {
            TraceEntryAction(surfaceId, "context_menu", "focus_workflow", entry);
            FocusWorkflow(entry.workflow);
        }
        ImGui.EndPopup();
    }

    private void DispatchEntryAction(
        ImageArtifact entry,
        string primaryAction,
        string shiftAction,
        string surfaceId,
        string source)
    {
        bool   shifted = ImGui.GetIO().KeyShift;
        string action  = shifted ? shiftAction : primaryAction;
        TraceEntryAction(surfaceId, source, action, entry, shifted);
        if (action == SelectArtifactAction || action == LegacySelectOutputAction)
            _ctx.Workspace.SelectArtifactEntry(entry, true);
        else if (action == "show_on_bench")
            _ctx.RevealArtifactEntry(entry, "bench");
        else if (action == "show_on_preview")
            _ctx.RevealArtifactEntry(entry, "preview");
        else if (action == "focus_workflow")
            FocusWorkflow(entry.workflow);
    }

    private void TraceEntryAction(
        string surfaceId,
        string source,
        string action,
        ImageArtifact entry,
        bool? shifted = null)
    {
        string detail =
            $"surface_id={surfaceId} source={source} action={action} "
            + $"artifact={entry.artifact} workflow={entry.workflow} "
            + $"prompt={entry.prompt} node={entry.node}";
        if (shifted is not null) detail += $" shifted={shifted.Value}";
        _log.TraceEvent("history.entry.action", detail);
    }

    private ImageArtifact? GetSelectedHistoryEntry(
        string scope,
        IReadOnlyList<ImageArtifact> entries)
    {
        // Selection lives on the workspace, not on the raw store: it's UX state,
        // not history state. Workflow surfaces highlight the display artifact,
        // which intentionally falls back to the latest artifact when no strict
        // selection exists yet.
        WorkflowId? activeWorkflow = _ctx.GetActiveWorkflow();
        ImageArtifact? selected = activeWorkflow is { } workflow
            ? _ctx.Workspace.GetDisplayArtifact(workflow)
            : _ctx.Workspace.GetSelectedArtifact(null);
        if (scope != "workflow") return selected;
        return entries.FirstOrDefault(entry => selected is not null && entry.artifact == selected.artifact)
               ?? entries.FirstOrDefault();
    }

    private string FormatEntryTooltip(ImageArtifact entry)
    {
        string  workflowLabel = GetWorkspaceLabel(entry.workflow);
        string? prompt        = entry.prompt;
        string promptLabel = string.IsNullOrEmpty(prompt)
            ? "-"
            : prompt[..Math.Min(12, prompt.Length)];
        string filename                              = entry.filename;
        if (string.IsNullOrEmpty(filename)) filename = "artifact";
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
        workflow is not { } workflowId ? "<none>" : _ctx.Workspace[workflowId]?.Name ?? "<missing>";

    private void FocusWorkflow(WorkflowId? workflow)
    {
        WorkflowTab? tab = workflow is not { } workflowId ? null : _ctx.Workspace[workflowId];
        if (tab is not null)
            _ctx.Workspace.Activate(tab.ID);
    }

    private int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (int i = 0; i < values.Count; i++)
            if (values[i] == value)
                return i;
        return 0;
    }
}
