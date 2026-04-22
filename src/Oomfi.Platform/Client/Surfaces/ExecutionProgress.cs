namespace Oomfi.Platform;

/// <summary>
/// Shared execution-progress helper — "is there a signal worth surfacing?"
///
/// Oomfi has one truthful live execution scalar: the ComfyUI listener's
/// current node progress. The chrome provider that renders that signal
/// into the status rail lives app-side (Oomfi.OmfiExecutionChromeProvider)
/// because it reaches into the oomfi-specific rail vocabulary; this
/// SPI-level helper only keeps the visibility predicate so Platform-level
/// surfaces (runner panel etc.) can use the same truth.
///
/// TODO[integration]: ChromeRailProvider / ChromeRailStrip / ChromeRailSlot /
/// ChromeRailItem / ChromeRailAnchor (vibekit/widgets/chrome, W1-W11),
/// draw_progress_track (vibekit/widgets).
/// </summary>
public static class ExecutionProgress
{
    /// <summary>Whether oomfi currently has live execution signal worth surfacing.</summary>
    public static bool IsVisible(ServerExecutionView view) =>
        view.Executing || view.ActiveCount > 0;
}
