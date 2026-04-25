namespace Oomfi;

/// <summary>
/// Runner window — dockable tool surface for the execution control panel.
///
/// A thin host: `GuiInside` delegates to <see cref="RunnerGUI"/>.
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
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.runner");

    private ComfyNet?  _net;
    private RunnerGUI? _runner;

    public override string  Title => "Runner";
    public override string? Icon  => null;

    public RunnerWindow(OomfiApp app) : base(app) { }

    public void SetServer(ComfyNet server)
    {
        _net    = server;
        _runner = new RunnerGUI(server);
        _log.TraceEvent("runner.window.server_set", $"address={server.Address}");
    }

    public override void GUI_Inside()
    {
        RunnerGUI? runner = _runner;
        if (runner is null)
        {
            ig.TextDisabled("Runner: server not set");
            return;
        }
        runner.GUI();
    }
}
