using System.Text.Json.Nodes;
using Vibekit.Platform.Layout;

namespace Oomfi;



/// <summary>Per-window layout config stored under the window's layout slot.</summary>
public sealed record HistoryWindowConfig(
    string Scope = "global",
    string Presentation = "table",
    string PrimaryAction = "select_output",
    string ShiftAction = "show_on_bench");

/// <summary>Global-first output history with workflow drill-down.</summary>
public sealed class HistoryWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.history");

    private readonly HistorySurfaceContext _ctx;
    private HistoryWindowConfig _layout = new();

    public HistoryWindow(OomfiApp app) : base(app, "History")
    {
        _ctx = new HistorySurfaceContext(
            outputHistory: ResolveOutputHistory(app),
            workspace: app.Workspace,
            activeWorkflowId: () => app.Workspace.ActiveId);
    }

    public override void GuiInside()
    {
        GuiToolbar();
        ImGui.Separator();

        var empty = Scope == "global"
            ? "Outputs from all workflows will appear here"
            : "Outputs from the active workflow will appear here";

        // TODO[integration]: HistorySurface.Gui is still partially stubbed in
        // oomfi/src/Oomfi.Platform/Client/Surfaces/HistorySurface.cs. The
        // window now passes the same context/action contract as python
        // history_window.py; the shared surface must finish querying/rendering.
        HistorySurface.Gui(_ctx,
            surfaceId: "history_window",
            scope: Scope,
            presentation: Presentation,
            primaryAction: PrimaryAction,
            shiftAction: ShiftAction,
            emptyMessage: empty,
            onFallbackAction: App.Net.DeleteHistoryEntry);
    }

    public override JsonObject? CaptureLayoutState() => new()
    {
        ["scope"] = Scope,
        ["presentation"] = Presentation,
        ["primary_action"] = PrimaryAction,
        ["shift_action"] = ShiftAction,
    };

    public override object? DecodeLayoutState(JsonObject config) => DecodeHistoryWindowConfig(config);

    public override void RestoreLayoutState(object? config)
    {
        _layout = config switch
        {
            HistoryWindowConfig state => state,
            JsonObject obj => DecodeHistoryWindowConfig(obj),
            IReadOnlyDictionary<string, object?> legacy => DecodeHistoryWindowConfig(legacy),
            _ => new HistoryWindowConfig(),
        };
        _trace.TraceEvent("history.window.layout.restored",
            $"scope={Scope} presentation={Presentation} primary={PrimaryAction} shift={ShiftAction}");
    }

    private string Scope => _layout.Scope;
    private string Presentation => _layout.Presentation;
    private string PrimaryAction => _layout.PrimaryAction;
    private string ShiftAction => _layout.ShiftAction;

    private static WorkflowOutputHistory ResolveOutputHistory(OomfiApp app)
    {
        // TODO[integration]: replace this scoped bridge with
        // OomfiApp.OutputHistory once the composition root exposes the same
        // narrow collaborator property that Python history_window.py reads.
        var field = typeof(OomfiApp).GetField("_outputHistory",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        if (field?.GetValue(app) is WorkflowOutputHistory history)
            return history;
        throw new InvalidOperationException("HistoryWindow constructed before OomfiApp output history exists.");
    }

    private static HistoryWindowConfig DecodeHistoryWindowConfig(IReadOnlyDictionary<string, object?> raw)
    {
        var scope = ReadString(raw, "scope", "global");
        if (!Contains(HistorySurface.Scopes, scope)) scope = "global";

        var presentation = ReadString(raw, "presentation", "table");
        if (!Contains(HistorySurface.Presentations, presentation)) presentation = "table";

        var primaryAction = ReadString(raw, "primary_action", "select_output");
        if (!ContainsAction(primaryAction)) primaryAction = "select_output";

        var shiftAction = ReadString(raw, "shift_action", "show_on_bench");
        if (!ContainsAction(shiftAction)) shiftAction = "show_on_bench";

        return new HistoryWindowConfig(
            Scope: scope,
            Presentation: presentation,
            PrimaryAction: primaryAction,
            ShiftAction: shiftAction);
    }

    private static HistoryWindowConfig DecodeHistoryWindowConfig(JsonObject raw)
    {
        var scope = ReadString(raw, "scope", "global");
        if (!Contains(HistorySurface.Scopes, scope)) scope = "global";

        var presentation = ReadString(raw, "presentation", "table");
        if (!Contains(HistorySurface.Presentations, presentation)) presentation = "table";

        var primaryAction = ReadString(raw, "primary_action", "select_output");
        if (!ContainsAction(primaryAction)) primaryAction = "select_output";

        var shiftAction = ReadString(raw, "shift_action", "show_on_bench");
        if (!ContainsAction(shiftAction)) shiftAction = "show_on_bench";

        return new HistoryWindowConfig(
            Scope: scope,
            Presentation: presentation,
            PrimaryAction: primaryAction,
            ShiftAction: shiftAction);
    }

    private static string ReadString(
        IReadOnlyDictionary<string, object?> raw,
        string key,
        string fallback)
    {
        if (!raw.TryGetValue(key, out var value) || value is null) return fallback;
        if (value is string s && !string.IsNullOrEmpty(s)) return s;
        if (value is JsonElement { ValueKind: JsonValueKind.String } e)
        {
            var text = e.GetString();
            return string.IsNullOrEmpty(text) ? fallback : text;
        }
        var converted = value.ToString();
        return string.IsNullOrEmpty(converted) ? fallback : converted;
    }

    private static string ReadString(JsonObject raw, string key, string fallback)
    {
        if (!raw.TryGetPropertyValue(key, out var value) || value is null) return fallback;
        var converted = value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : value.ToString();
        return string.IsNullOrEmpty(converted) ? fallback : converted;
    }

    private static bool Contains(IReadOnlyList<string> values, string candidate)
    {
        for (var i = 0; i < values.Count; i++)
            if (values[i] == candidate)
                return true;
        return false;
    }

    private static bool ContainsAction(string candidate)
    {
        for (var i = 0; i < HistorySurface.Actions.Count; i++)
            if (HistorySurface.Actions[i].Name == candidate)
                return true;
        return false;
    }

    private void SetScope(string value)
    {
        if (Scope == value) return;
        _layout = _layout with { Scope = value };
        _trace.TraceEvent("history.window.scope", value);
    }

    private void SetPresentation(string value)
    {
        if (Presentation == value) return;
        _layout = _layout with { Presentation = value };
        _trace.TraceEvent("history.window.presentation", value);
    }

    private void SetPrimaryAction(string value)
    {
        if (PrimaryAction == value) return;
        _layout = _layout with { PrimaryAction = value };
        _trace.TraceEvent("history.window.primary_action", value);
    }

    private void SetShiftAction(string value)
    {
        if (ShiftAction == value) return;
        _layout = _layout with { ShiftAction = value };
        _trace.TraceEvent("history.window.shift_action", value);
    }

    private void GuiToolbar()
    {
        GuiChoice("Scope", Scope, HistorySurface.Scopes, SetScope);
        ImGui.SameLine();
        GuiChoice("Presentation", Presentation, HistorySurface.Presentations, SetPresentation);
        ImGui.SameLine();
        GuiActionChoice("Primary click", PrimaryAction, SetPrimaryAction);
        ImGui.SameLine();
        GuiActionChoice("Shift+click", ShiftAction, SetShiftAction);
    }

    private static void GuiChoice(
        string label,
        string current,
        IReadOnlyList<string> values,
        Action<string> onChanged)
    {
        var index = 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] == current)
            {
                index = i;
                break;
            }
        }

        var items = new string[values.Count];
        for (var i = 0; i < values.Count; i++) items[i] = values[i];
        if (ImGui.Combo(label, ref index, items, items.Length))
            onChanged(values[index]);
    }

    private static void GuiActionChoice(string label, string current, Action<string> onChanged)
    {
        var index = 0;
        var labels = new string[HistorySurface.Actions.Count];
        for (var i = 0; i < HistorySurface.Actions.Count; i++)
        {
            var action = HistorySurface.Actions[i];
            labels[i] = action.Label;
            if (action.Name == current) index = i;
        }

        if (ImGui.Combo(label, ref index, labels, labels.Length))
            onChanged(HistorySurface.Actions[index].Name);
    }
}
