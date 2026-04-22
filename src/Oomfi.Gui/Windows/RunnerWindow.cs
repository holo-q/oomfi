namespace Oomfi.Gui.Windows;

/// <summary>
/// Runner window — dockable tool surface for the execution control panel.
///
/// A thin host: `GuiInside` delegates to <see cref="Widgets.GuiRunnerPanel"/>.
/// Pairs with <see cref="Nodes.RunnerGizmo"/>, which embeds the same panel as
/// a canvas overlay. Keeping both hosts thin means the Runner's vocabulary
/// lives in one place (runner_panel.py) and neither host accidentally grows
/// its own verbs.
///
/// Docks at the bottom by default so the Runner reads as a transport strip
/// under the node editor. Users who prefer it on the canvas itself can hide
/// this window and keep the <see cref="Nodes.RunnerGizmo"/> visible; both
/// surfaces present the same affordances.
/// </summary>
public sealed class RunnerWindow : BaseWindow
{
    // TODO[integration]: AppNet, AppContext types (W14)
    private object? _server;

    public RunnerWindow(object app) : base(app, "Runner")
    {
    }

    public void BindServer(object server) => _server = server;

    public override void GuiInside()
    {
        var server = _server;
        if (server is null)
        {
            ImGui.TextDisabled("Runner: server not bound");
            return;
        }
        // TODO[integration]: gui_runner_panel(server, server.execution_view())
    }
}
