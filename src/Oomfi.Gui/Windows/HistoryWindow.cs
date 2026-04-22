namespace Oomfi.Gui.Windows;

using Oomfi.Gui.GuiSurfaces;

/// <summary>Per-window layout config stored under the window's layout slot.</summary>
public sealed record HistoryWindowConfig(
    string Scope = "global",
    string Presentation = "table",
    string PrimaryAction = "select_output",
    string ShiftAction = "show_on_bench");

/// <summary>Global-first output history with workflow drill-down.</summary>
public sealed class HistoryWindow : BaseWindow
{
    private readonly HistorySurfaceContext _ctx;

    public HistoryWindow(object app) : base(app, "History")
    {
        // TODO[integration]: bind OomfiApp.OutputHistory / Workspace / ActiveWorkflowId
        _ctx = new HistorySurfaceContext(
            outputHistory: null!,
            workspace: null!,
            activeWorkflowId: () => null);
    }

    public override void GuiInside()
    {
        HistorySurface.GuiToolbar(Scope, Presentation, SetScope, SetPresentation);
        ImGui.Separator();

        var empty = Scope == "global"
            ? "Outputs from all workflows will appear here"
            : "Outputs from the active workflow will appear here";

        HistorySurface.Gui(_ctx,
            surfaceId: "history_window",
            scope: Scope,
            presentation: Presentation,
            primaryAction: PrimaryAction,
            shiftAction: ShiftAction,
            emptyMessage: empty,
            onFallbackAction: null /* TODO[integration]: App.Net.DeleteHistoryEntry */);
    }

    private string Scope => Layout().Scope;
    private string Presentation => Layout().Presentation;
    private string PrimaryAction => Layout().PrimaryAction;
    private string ShiftAction => Layout().ShiftAction;

    private HistoryWindowConfig Layout() => new(); // TODO[integration]: decode_layout_window_config

    private void SetScope(string v) { /* TODO[integration]: UpdateLayout(scope: v) */ }
    private void SetPresentation(string v) { /* TODO[integration]: UpdateLayout(presentation: v) */ }
}
