namespace Oomfi.Gui.Windows;

/// <summary>
/// Bench window — centered media viewer for the active workflow output.
///
/// Bench is intentionally thin. The interaction model belongs to vibekit's
/// media canvas substrate: screen-space backdrop, centered world-space image,
/// controller-owned pan/zoom/double-click fit. Oomfi's responsibility is only
/// selecting which workflow output is currently being shown.
///
/// TODO[integration]: MediaCanvasWindow base (vibekit/canvas, W1-W11)
/// </summary>
public sealed class BenchWindow : BaseWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.bench");

    private string? _lastMediaSignature;

    public BenchWindow(object app) : base(app, "Bench")
    {
    }

    // TODO[integration]: cast to OomfiApp to access output_history / workspace / windowset.

    public override void GuiInside()
    {
        TraceMediaTarget();
        // TODO[integration]: super().gui_inside() — delegates to MediaCanvasWindow.
    }

    private void TraceMediaTarget()
    {
        // TODO[integration]: port trace logic once OutputHistory/Workspace are in Oomfi.Session.
    }

    public object? GetMediaEntry() => ActiveEntry();

    private object? ActiveEntry() => null; // TODO[integration]

    public string? MediaSignature(object? entry) => null; // TODO[integration]

    private void GuiMediaToolbar()
    {
        // Prev / Next / History buttons — reads OomfiApp.OutputHistory and WindowSet.
        // TODO[integration]
    }
}
