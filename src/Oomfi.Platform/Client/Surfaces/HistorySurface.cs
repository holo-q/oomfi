namespace Oomfi.Platform;

/// <summary>
/// The exact collaborators the history surface functions need. Replaces the
/// "app as backpack" anti-pattern: inject only what this surface actually
/// uses instead of threading the entire app shell through every call.
/// </summary>
public sealed class HistorySurfaceContext
{
    public object OutputHistory { get; }
    public object Workspace { get; }
    public Func<string?> ActiveWorkflowId { get; }

    public HistorySurfaceContext(object outputHistory, object workspace, Func<string?> activeWorkflowId)
    {
        OutputHistory = outputHistory ?? throw new ArgumentNullException(nameof(outputHistory));
        Workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        ActiveWorkflowId = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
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
    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.history.surface");
    private static readonly Dictionary<string, string> lastScopeBySurface = new();
    private static readonly Dictionary<string, string> lastPresentationBySurface = new();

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

    public static IReadOnlyList<object> QueryEntries(HistorySurfaceContext ctx, string scope)
    {
        var workflowId = scope == "workflow" ? ctx.ActiveWorkflowId() : null;
        var result = Invoke(ctx.OutputHistory, "GetHistoryEntries", [workflowId]);
        var entries = new List<object>();
        if (result is System.Collections.IEnumerable enumerable)
        {
            foreach (var entry in enumerable)
                if (entry is not null) entries.Add(entry);
        }
        return entries;
    }

    public static void GuiToolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation)
    {
        GuiToolbar(currentScope, currentPresentation, onScope, onPresentation, "history_toolbar");
    }

    public static void GuiToolbar(
        string currentScope,
        string currentPresentation,
        Action<string> onScope,
        Action<string> onPresentation,
        string surfaceId)
    {
        if (!lastScopeBySurface.TryGetValue(surfaceId, out var prevScope) || prevScope != currentScope)
        {
            trace.TraceTransition("history.toolbar.scope", prevScope ?? "<none>", currentScope);
            lastScopeBySurface[surfaceId] = currentScope;
        }

        var scopeIdx = IndexOf(Scopes, currentScope);
        ImGui.SetNextItemWidth(120.0f);
        if (ImGui.Combo("Scope", ref scopeIdx, ["Global", "Workflow"], Scopes.Count))
            onScope(Scopes[Math.Clamp(scopeIdx, 0, Scopes.Count - 1)]);

        ImGui.SameLine();
        if (!lastPresentationBySurface.TryGetValue(surfaceId, out var prevPresentation)
            || prevPresentation != currentPresentation)
        {
            trace.TraceTransition("history.toolbar.presentation", prevPresentation ?? "<none>", currentPresentation);
            lastPresentationBySurface[surfaceId] = currentPresentation;
        }

        var presentationIdx = IndexOf(Presentations, currentPresentation);
        ImGui.SetNextItemWidth(130.0f);
        if (ImGui.Combo("Presentation", ref presentationIdx, ["Table", "Strip"], Presentations.Count))
            onPresentation(Presentations[Math.Clamp(presentationIdx, 0, Presentations.Count - 1)]);
    }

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
        var entries = QueryEntries(ctx, scope);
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
        IReadOnlyList<object> entries,
        string scope,
        string primaryAction,
        string shiftAction)
    {
        var selected = GetSelectedHistoryEntry(ctx, scope);
        var selectedId = PropString(selected, "Id");

        ImGui.BeginChild($"{surfaceId}_strip", new Vec2(0, 0));
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var textureId = PropInt(entry, "TextureId");
            var height = PropInt(entry, "Height");
            if (textureId == 0 || height <= 0) continue;
            if (i > 0) ImGui.SameLine();
            var width = PropInt(entry, "Width");
            var thumbW = StripThumbH * (width / Math.Max(1.0f, height));
            var isSelected = selectedId == PropString(entry, "Id");
            if (isSelected) ImGui.PushStyleColor(ImGuiCol.Button, new Vec4(1.0f, 1.0f, 1.0f, 0.18f));
            if (ImGui.ImageButton(
                    $"##{surfaceId}_strip_{PropString(entry, "Id")}",
                    new IntPtr(textureId),
                    new Vec2(thumbW, StripThumbH)))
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
        IReadOnlyList<object> entries,
        string scope,
        string primaryAction,
        string shiftAction,
        Action<string>? onFallbackAction)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.RowBg
            | ImGuiTableFlags.BordersInnerH
            | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable($"{surfaceId}_table", 5, flags, new Vec2(0, 0))) return;

        ImGui.TableSetupColumn("Thumb", ImGuiTableColumnFlags.WidthFixed, 56.0f);
        ImGui.TableSetupColumn("Output");
        ImGui.TableSetupColumn("Workflow");
        ImGui.TableSetupColumn("Prompt");
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 88.0f);
        ImGui.TableHeadersRow();

        var selected = GetSelectedHistoryEntry(ctx, scope);
        var selectedId = PropString(selected, "Id");

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var entryId = PropString(entry, "Id") ?? string.Empty;
            var workflowId = PropString(entry, "WorkflowId") ?? string.Empty;
            var promptId = PropString(entry, "PromptId");
            var workflowLabel = WorkspaceLabel(ctx, workflowId);
            var promptLabel = string.IsNullOrEmpty(promptId)
                ? "-"
                : promptId[..Math.Min(10, promptId.Length)];
            var whenLabel = FormatAge(PropDouble(entry, "CreatedAt"));

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var textureId = PropInt(entry, "TextureId");
            var height = PropInt(entry, "Height");
            if (textureId != 0 && height > 0)
            {
                var width = PropInt(entry, "Width");
                var thumbW = TableThumbH * (width / Math.Max(1.0f, height));
                if (ImGui.ImageButton(
                        $"##{surfaceId}_thumb_{entryId}",
                        new IntPtr(textureId),
                        new Vec2(Math.Min(64.0f, thumbW), TableThumbH)))
                    DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            }
            else
            {
                ImGui.TextDisabled("n/a");
            }
            GuiEntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            var rowLabel = PropString(entry, "Filename");
            if (string.IsNullOrEmpty(rowLabel))
                rowLabel = $"{PropInt(entry, "Width")}x{PropInt(entry, "Height")}";
            if (ImGui.Selectable(rowLabel, selectedId == entryId, ImGuiSelectableFlags.SpanAllColumns))
                DispatchEntryAction(ctx, entry, primaryAction, shiftAction, surfaceId, "primary_click");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(FormatEntryTooltip(ctx, entry));
            GuiEntryContext(ctx, surfaceId, entry);

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"{workflowLabel}##{surfaceId}_wf_{entryId}"))
            {
                TraceEntryAction(surfaceId, "workflow_column", "focus_workflow", entry);
                Invoke(ctx.Workspace, "Activate", [workflowId]);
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

    private static void GuiEntryContext(HistorySurfaceContext ctx, string surfaceId, object entry)
    {
        if (!ImGui.BeginPopupContextItem($"##{surfaceId}_ctx_{PropString(entry, "Id")}")) return;
        if (ImGui.MenuItem("Select output"))
        {
            TraceEntryAction(surfaceId, "context_menu", "select_output", entry);
            Invoke(ctx.Workspace, "SelectOutputEntry", [entry, true]);
        }
        if (ImGui.MenuItem("Show on Bench"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_bench", entry);
            Invoke(ctx.Workspace, "RevealOutputEntry", [entry, "bench"]);
        }
        if (ImGui.MenuItem("Show on Preview"))
        {
            TraceEntryAction(surfaceId, "context_menu", "show_on_preview", entry);
            Invoke(ctx.Workspace, "RevealOutputEntry", [entry, "preview"]);
        }
        if (ImGui.MenuItem("Focus workflow"))
        {
            TraceEntryAction(surfaceId, "context_menu", "focus_workflow", entry);
            Invoke(ctx.Workspace, "Activate", [PropString(entry, "WorkflowId")]);
        }
        ImGui.EndPopup();
    }

    private static void DispatchEntryAction(
        HistorySurfaceContext ctx,
        object entry,
        string primaryAction,
        string shiftAction,
        string surfaceId,
        string source)
    {
        var shifted = ImGui.GetIO().KeyShift;
        var action = shifted ? shiftAction : primaryAction;
        TraceEntryAction(surfaceId, source, action, entry, shifted);
        if (action == "select_output")
            Invoke(ctx.Workspace, "SelectOutputEntry", [entry, true]);
        else if (action == "show_on_bench")
            Invoke(ctx.Workspace, "RevealOutputEntry", [entry, "bench"]);
        else if (action == "show_on_preview")
            Invoke(ctx.Workspace, "RevealOutputEntry", [entry, "preview"]);
        else if (action == "focus_workflow")
            Invoke(ctx.Workspace, "Activate", [PropString(entry, "WorkflowId")]);
    }

    private static void TraceEntryAction(
        string surfaceId,
        string source,
        string action,
        object entry,
        bool? shifted = null)
    {
        var detail =
            $"surface_id={surfaceId} source={source} action={action} "
            + $"entry_id={PropString(entry, "Id")} workflow_id={PropString(entry, "WorkflowId")} "
            + $"prompt_id={PropString(entry, "PromptId")} node_id={PropString(entry, "NodeId")}";
        if (shifted is not null) detail += $" shifted={shifted.Value}";
        trace.TraceEvent("history.entry.action", detail);
    }

    private static object? GetSelectedHistoryEntry(HistorySurfaceContext ctx, string scope)
    {
        var workflowId = scope == "workflow" ? ctx.ActiveWorkflowId() : null;
        return Invoke(ctx.OutputHistory, "GetSelectedHistoryEntry", [workflowId]);
    }

    private static string FormatEntryTooltip(HistorySurfaceContext ctx, object entry)
    {
        var workflowLabel = WorkspaceLabel(ctx, PropString(entry, "WorkflowId"));
        var promptId = PropString(entry, "PromptId");
        var promptLabel = string.IsNullOrEmpty(promptId)
            ? "-"
            : promptId[..Math.Min(12, promptId.Length)];
        var filename = PropString(entry, "Filename");
        if (string.IsNullOrEmpty(filename)) filename = "output";
        return $"{filename}\n{workflowLabel}\nPrompt {promptLabel}";
    }

    private static string FormatAge(double createdAt)
    {
        var delta = Math.Max(0.0, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - createdAt);
        if (delta < 60.0) return $"{(int)delta}s";
        if (delta < 3600.0) return $"{(int)(delta / 60.0)}m";
        if (delta < 86400.0) return $"{(int)(delta / 3600.0)}h";
        return $"{(int)Math.Floor(delta / 86400.0)}d";
    }

    private static string WorkspaceLabel(HistorySurfaceContext ctx, string? workflowId)
    {
        var value = Invoke(ctx.Workspace, "GetLabel", [workflowId]) as string;
        return value ?? workflowId ?? string.Empty;
    }

    private static int IndexOf(IReadOnlyList<string> values, string value)
    {
        for (var i = 0; i < values.Count; i++)
            if (values[i] == value) return i;
        return 0;
    }

    private static string? PropString(object? target, string name) =>
        GetProperty(target, name)?.ToString();

    private static int PropInt(object? target, string name)
    {
        var value = GetProperty(target, name);
        return value is null ? 0 : Convert.ToInt32(value);
    }

    private static double PropDouble(object? target, string name)
    {
        var value = GetProperty(target, name);
        return value is null ? 0.0 : Convert.ToDouble(value);
    }

    private static object? GetProperty(object? target, string name)
    {
        if (target is null) return null;
        return target.GetType().GetProperty(name)?.GetValue(target);
    }

    private static object? Invoke(object target, string methodName, object?[] args)
    {
        var methods = target.GetType().GetMethods();
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            if (method.Name != methodName) continue;
            var parameters = method.GetParameters();
            if (parameters.Length < args.Length) continue;
            var invokeArgs = new object?[parameters.Length];
            var compatible = true;
            for (var j = 0; j < parameters.Length; j++)
            {
                if (j < args.Length)
                {
                    invokeArgs[j] = args[j];
                    continue;
                }
                if (parameters[j].HasDefaultValue)
                {
                    invokeArgs[j] = parameters[j].DefaultValue;
                    continue;
                }
                compatible = false;
                break;
            }
            if (!compatible) continue;
            return method.Invoke(target, invokeArgs);
        }
        throw new InvalidOperationException(
            $"HistorySurface requires {target.GetType().Name}.{methodName}; "
            + "ensure the Oomfi app wires WorkflowOutputHistory and AppWorkspace into HistorySurfaceContext.");
    }
}
