using Oomfi.Widgets;

using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>Global-first artifact history with workflow drill-down.</summary>
public sealed class HistoryWindow : BaseWindow<HistoryWindow.State>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.history");

    private readonly HistoryUi        _historyUi;
    private readonly Action<string>?  _deleteHistoryEntry;

    /// <summary>Per-window layout state stored under the window's layout slot.</summary>
    public class State
    {
        public string scope         = "global";
        public string presentation  = "table";
        public string primaryAction = HistoryUi.SELECT_ARTIFACT_ACTION;
        public string shiftAction   = "show_on_bench";
    }

    // Pre-extracted label arrays for ig.Combo. Source lists are static
    // readonly on HistoryUI, so these materialize once at class init
    // instead of once per frame per combo (was 3x string[] + 2x string[]
    // allocations per GuiToolbar call).
    private static readonly string[] _scopeLabels        = ToArray(HistoryUi.SCOPES);
    private static readonly string[] _presentationLabels = ToArray(HistoryUi.PRESENTATIONS);
    private static readonly string[] _actionLabels       = ExtractActionLabels();

    private static string[] ToArray(IReadOnlyList<string> source)
    {
        string[] result                                  = new string[source.Count];
        for (int i = 0; i < source.Count; i++) result[i] = source[i];
        return result;
    }

    private static string[] ExtractActionLabels()
    {
        IReadOnlyList<(string Name, string Label)> actions = HistoryUi.ACTIONS;
        string[]                                   result  = new string[actions.Count];
        for (int i = 0; i < actions.Count; i++) result[i]  = actions[i].Label;
        return result;
    }

    public override string  Title => "History";
    public override string? Icon  => null;
    public override string  StorageKey => "History";

    public HistoryWindow(
        AppKit app,
        HistoryUi historyUi,
        Action<string>? deleteHistoryEntry)
        : base(app)
    {
        _historyUi          = historyUi ?? throw new ArgumentNullException(nameof(historyUi));
        _deleteHistoryEntry = deleteHistoryEntry;
    }

    public override void GUI_Inside()
    {
        GUI_Toolbar();
        ig.Separator();

        string empty = state.scope == "global"
            ? "Artifacts from all workflows will appear here"
            : "Artifacts from the active workflow will appear here";

        _historyUi.GUI("history_window",
            state.scope,
            state.presentation,
            state.primaryAction,
            state.shiftAction,
            empty,
            _deleteHistoryEntry);
    }

    private void SetScope(string value)
    {
        if (state.scope == value) return;
        state.scope = value;
        _log.TraceEvent("history.window.scope", value);
    }

    private void SetPresentation(string value)
    {
        if (state.presentation == value) return;
        state.presentation = value;
        _log.TraceEvent("history.window.presentation", value);
    }

    private void SetPrimaryAction(string value)
    {
        if (state.primaryAction == value) return;
        state.primaryAction = value;
        _log.TraceEvent("history.window.primary_action", value);
    }

    private void SetShiftAction(string value)
    {
        if (state.shiftAction == value) return;
        state.shiftAction = value;
        _log.TraceEvent("history.window.shift_action", value);
    }

    private void GUI_Toolbar()
    {
        GUI_Choice("Scope", state.scope, HistoryUi.SCOPES, _scopeLabels, SetScope);
        ig.SameLine();
        GUI_Choice("Presentation", state.presentation, HistoryUi.PRESENTATIONS, _presentationLabels, SetPresentation);
        ig.SameLine();
        GUI_ActionChoice("Primary click", state.primaryAction, SetPrimaryAction);
        ig.SameLine();
        GUI_ActionChoice("Shift+click", state.shiftAction, SetShiftAction);
    }

    /// <summary>
    /// Render a combo for a string choice. Pass the pre-materialized label
    /// array (hoisted to a static readonly field so we don't allocate
    /// <c>new string[values.Count]</c> every frame).
    /// </summary>
    private static void GUI_Choice(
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
    /// Render a combo over <see cref="HistoryUi.ACTIONS"/>. Uses the
    /// hoisted label array so the toolbar stays allocation-free per frame.
    /// </summary>
    private static void GUI_ActionChoice(string label, string current, Action<string> onChanged)
    {
        IReadOnlyList<(string Name, string Label)> actions = HistoryUi.ACTIONS;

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
