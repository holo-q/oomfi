namespace Oomfi;

/// <summary>
/// Runner window — dockable tool surface for the execution control panel.
///
/// A thin host: `GuiInside` delegates to <see cref="GuiRunnerPanel"/>.
/// Pairs with <see cref="RunnerGizmo"/>, which embeds the same panel as
/// a canvas overlay. Keeping both hosts thin means the Runner's vocabulary
/// lives in one place (runner_panel.py) and neither host accidentally grows
/// its own verbs.
///
/// Docks at the bottom by default so the Runner reads as a transport strip
/// under the node editor. Users who prefer it on the canvas itself can hide
/// this window and keep the <see cref="RunnerGizmo"/> visible; both
/// surfaces present the same affordances.
/// </summary>
public sealed class RunnerWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.runner");

    private AppNet? _server;

    public override string Title => "Runner";
    public override string? Icon => null;

    public RunnerWindow(OomfiApp app) : base(app)
    {
    }

    public void BindServer(AppNet server)
    {
        _server = server;
        _trace.TraceEvent("runner.window.bound", $"address={server.Address}");
    }

    public override void GUI_Inside()
    {
        var server = _server;
        if (server is null)
        {
            ImGui.TextDisabled("Runner: server not bound");
            return;
        }
        // TODO[integration]: GuiRunnerPanel.Gui is still partially stubbed in
        // oomfi/src/Oomfi/Windows/GuiRunnerPanel.cs; this window now mirrors
        // python runner_window.py by hosting that shared panel with a live
        // AppNet + per-frame ServerExecutionView snapshot.
        GuiRunnerPanel.Gui(server, server.ExecutionView());
    }
}
