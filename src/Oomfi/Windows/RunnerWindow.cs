using Oomfi.Chrome;
using Oomfi.Platform.Net;

using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>
/// Runner window — dockable tool window for the execution control panel.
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
/// hosts present the same affordances.
/// </summary>
public sealed class RunnerWindow : BaseWindow
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.runner");

    private readonly RunnerGUI _runner;

    public override string  Title => "Runner";
    public override string? Icon  => null;

    public RunnerWindow(AppKit app, ComfyNet server) : base(app)
    {
        _runner = new RunnerGUI(server);
        _log.TraceEvent("runner.window.server_set", $"address={server.Address}");
    }

    public override void GUI_Inside()
    {
        _runner.GUI();
    }
}
