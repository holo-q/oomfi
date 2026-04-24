using System.Reflection;
using Vibekit.Platform.Layout;

namespace Oomfi;

/// <summary>Per-window layout state stored under the window's layout slot.</summary>
public sealed record HistoryWindowConfig
{
    public string Scope         { get; init; } = "global";
    public string Presentation  { get; init; } = "table";
    public string PrimaryAction { get; init; } = "select_output";
    public string ShiftAction   { get; init; } = "show_on_bench";
}

/// <summary>Global-first output history with workflow drill-down.</summary>
public sealed class HistoryWindow : BaseWindow<HistoryWindowConfig, OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.history");

    private readonly HistorySurfaceContext _ctx;

    public override string  Title => "History";
    public override string? Icon  => null;

    public HistoryWindow(OomfiApp app) : base(app)
    {
        _ctx = new HistorySurfaceContext(
            ResolveOutputHistory(app),
            app.Workspace,
            () => app.Workspace.ActiveId);
    }

    public override void GUI_Inside()
    {
        GuiToolbar();
        ig.Separator();

        string empty = Scope == "global"
            ? "Outputs from all workflows will appear here"
            : "Outputs from the active workflow will appear here";

        // TODO[integration]: HistorySurface.Gui is still partially stubbed in
        // oomfi/src/Oomfi.Platform/Client/Surfaces/HistorySurface.cs. The
        // window now passes the same context/action contract as python
        // history_window.py; the shared surface must finish querying/rendering.
        HistorySurface.Gui(_ctx,
            "history_window",
            Scope,
            Presentation,
            PrimaryAction,
            ShiftAction,
            empty,
            App.Net.DeleteHistoryEntry);
    }

    private string Scope         => state.Scope;
    private string Presentation  => state.Presentation;
    private string PrimaryAction => state.PrimaryAction;
    private string ShiftAction   => state.ShiftAction;

    private static WorkflowOutputHistory ResolveOutputHistory(OomfiApp app)
    {
        // TODO[integration]: replace this scoped bridge with
        // OomfiApp.OutputHistory once the composition root exposes the same
        // narrow collaborator property that Python history_window.py reads.
        FieldInfo? field = typeof(OomfiApp).GetField("_outputHistory",
            BindingFlags.Instance |
            BindingFlags.NonPublic);
        if (field?.GetValue(app) is WorkflowOutputHistory history)
            return history;
        throw new InvalidOperationException("HistoryWindow constructed before OomfiApp output history exists.");
    }

    private void SetScope(string value)
    {
        if (Scope == value) return;
        state = state with { Scope = value };
        _log.TraceEvent("history.window.scope", value);
    }

    private void SetPresentation(string value)
    {
        if (Presentation == value) return;
        state = state with { Presentation = value };
        _log.TraceEvent("history.window.presentation", value);
    }

    private void SetPrimaryAction(string value)
    {
        if (PrimaryAction == value) return;
        state = state with { PrimaryAction = value };
        _log.TraceEvent("history.window.primary_action", value);
    }

    private void SetShiftAction(string value)
    {
        if (ShiftAction == value) return;
        state = state with { ShiftAction = value };
        _log.TraceEvent("history.window.shift_action", value);
    }

    private void GuiToolbar()
    {
        GuiChoice("Scope", Scope, HistorySurface.Scopes, SetScope);
        ig.SameLine();
        GuiChoice("Presentation", Presentation, HistorySurface.Presentations, SetPresentation);
        ig.SameLine();
        GuiActionChoice("Primary click", PrimaryAction, SetPrimaryAction);
        ig.SameLine();
        GuiActionChoice("Shift+click", ShiftAction, SetShiftAction);
    }

    private static void GuiChoice(
        string label,
        string current,
        IReadOnlyList<string> values,
        Action<string> onChanged)
    {
        int index = 0;
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] == current)
            {
                index = i;
                break;
            }
        }

        string[] items                                  = new string[values.Count];
        for (int i = 0; i < values.Count; i++) items[i] = values[i];
        if (ig.Combo(label, ref index, items, items.Length))
            onChanged(values[index]);
    }

    private static void GuiActionChoice(string label, string current, Action<string> onChanged)
    {
        int      index  = 0;
        string[] labels = new string[HistorySurface.Actions.Count];
        for (int i = 0; i < HistorySurface.Actions.Count; i++)
        {
            (string Name, string Label) action = HistorySurface.Actions[i];
            labels[i] = action.Label;
            if (action.Name == current) index = i;
        }

        if (ig.Combo(label, ref index, labels, labels.Length))
            onChanged(HistorySurface.Actions[index].Name);
    }
}
