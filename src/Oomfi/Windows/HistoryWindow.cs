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

    // Pre-extracted label arrays for ig.Combo. Source lists are static
    // readonly on HistorySurface, so these materialize once at class init
    // instead of once per frame per combo (was 3x string[] + 2x string[]
    // allocations per GuiToolbar call).
    private static readonly string[] _scopeLabels        = ToArray(HistorySurface.Scopes);
    private static readonly string[] _presentationLabels = ToArray(HistorySurface.Presentations);
    private static readonly string[] _actionLabels       = ExtractActionLabels();

    private static string[] ToArray(IReadOnlyList<string> source)
    {
        string[] result = new string[source.Count];
        for (int i = 0; i < source.Count; i++) result[i] = source[i];
        return result;
    }

    private static string[] ExtractActionLabels()
    {
        IReadOnlyList<(string Name, string Label)> actions = HistorySurface.Actions;
        string[] result = new string[actions.Count];
        for (int i = 0; i < actions.Count; i++) result[i] = actions[i].Label;
        return result;
    }

    private readonly HistorySurfaceContext _ctx;

    public override string  Title => "History";
    public override string? Icon  => null;

    public HistoryWindow(OomfiApp app) : base(app)
    {
        _ctx = new HistorySurfaceContext(
            app.OutputHistory,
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
        GuiChoice("Scope", Scope, HistorySurface.Scopes, _scopeLabels, SetScope);
        ig.SameLine();
        GuiChoice("Presentation", Presentation, HistorySurface.Presentations, _presentationLabels, SetPresentation);
        ig.SameLine();
        GuiActionChoice("Primary click", PrimaryAction, SetPrimaryAction);
        ig.SameLine();
        GuiActionChoice("Shift+click", ShiftAction, SetShiftAction);
    }

    /// <summary>
    /// Render a combo for a string choice. Pass the pre-materialized label
    /// array (hoisted to a static readonly field so we don't allocate
    /// <c>new string[values.Count]</c> every frame).
    /// </summary>
    private static void GuiChoice(
        string label,
        string current,
        IReadOnlyList<string> values,
        string[] items,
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

        if (ig.Combo(label, ref index, items, items.Length))
            onChanged(values[index]);
    }

    /// <summary>
    /// Render a combo over <see cref="HistorySurface.Actions"/>. Uses the
    /// hoisted label array so the toolbar stays allocation-free per frame.
    /// </summary>
    private static void GuiActionChoice(string label, string current, Action<string> onChanged)
    {
        IReadOnlyList<(string Name, string Label)> actions = HistorySurface.Actions;
        int index = 0;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i].Name == current)
            {
                index = i;
                break;
            }
        }

        if (ig.Combo(label, ref index, _actionLabels, _actionLabels.Length))
            onChanged(actions[index].Name);
    }
}
