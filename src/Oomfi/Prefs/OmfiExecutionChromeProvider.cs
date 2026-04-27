using Oomfi.Platform.Net;

namespace Oomfi.Prefs;

/// <summary>
/// Expose live ComfyUI execution progress in the centered status rail.
///
/// Oomfi has one truthful live execution scalar: the ComfyUI listener's
/// current node progress. The top runner strip and the bottom status
/// rail should project that signal through one vocabulary instead of
/// drifting into two different "what does progress mean?" stories.
///
/// Port of Python <c>oomfi.gui.execution_progress.OmfiExecutionChromeProvider</c>.
/// (Previously misnamed <c>OomfiExecutionChromeProvider</c> and misplaced
/// under Oomfi.Platform — corrected here: class lives app-side because
/// it renders into the oomfi-specific status rail, not the shared SPI.)
///
/// TODO[integration]: ChromeRailProvider interface, ChromeRailItem /
/// ChromeRailStrip / ChromeRailSlot / ChromeRailAnchor, draw_progress_track.
/// The concrete rail-item wiring (_items, _render, _width, _visible,
/// _detail_label, _tooltip) depends on those types being available in
/// Vibekit.Core.Chrome. For now the class exposes the minimum surface the
/// app setup references: ctor, ProviderId, Priority, GetFrameSignature.
/// </summary>
public sealed class OmfiExecutionChromeProvider : ChromeRailProvider
{
    public const string ID            = "oomfi-execution-status";
    public const int    RAIL_PRIORITY = 5;

    public override string ProviderId => ID;
    public override int    Priority   => RAIL_PRIORITY;

    private readonly ComfyNet _net;

    public OmfiExecutionChromeProvider(ComfyNet net)
    {
        _net = net;
    }

    /// <summary>
    /// Whether oomfi currently has live execution signal worth surfacing.
    /// Port of Python <c>execution_progress_visible(view)</c>, collapsed onto
    /// the net actor so callers do not manufacture per-frame view objects.
    /// </summary>
    public static bool IsVisible(ComfyNet net) => net.ExecutionProgressVisible();

    public override object? GetFrameSignature() => IsVisible(_net);
}
