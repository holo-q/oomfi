namespace Oomfi.Gui.GuiSurfaces;

/// <summary>
/// Shared execution-progress chrome for runner surfaces and status rails.
///
/// Oomfi has one truthful live execution scalar: the ComfyUI listener's
/// current node progress. The top runner strip and the bottom status rail
/// should project that signal through one vocabulary instead of drifting
/// into two different "what does progress mean?" stories.
///
/// TODO[integration]: ServerExecutionView (W14), ChromeRailProvider /
/// ChromeRailStrip / ChromeRailSlot / ChromeRailItem / ChromeRailAnchor
/// (vibekit/widgets/chrome, W1-W11), draw_progress_track (vibekit/widgets).
/// </summary>
public static class ExecutionProgress
{
    /// <summary>Whether oomfi currently has live execution signal worth surfacing.</summary>
    public static bool IsVisible(object view)
    {
        _ = view;
        return false; // TODO[integration]: view.Executing || view.ActiveCount > 0
    }
}

/// <summary>Expose live ComfyUI execution progress in the centered status rail.</summary>
public sealed class OomfiExecutionChromeProvider
{
    public const string ProviderId = "oomfi-execution-status";
    public const int Priority = 5;

    private readonly Func<object> _getView;

    public OomfiExecutionChromeProvider(Func<object> getView) => _getView = getView;

    public object? GetFrameSignature() => ExecutionProgress.IsVisible(_getView());

    // TODO[integration]: GetStatusItems / Render / Tooltip / DetailLabel port
    //                    once ChromeRailStrip and related types are available.
}
