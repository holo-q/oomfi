using System.Text.Json.Nodes;

namespace Oomfi;

/// <summary>
/// Window-owned routing policy for toolbar-like node-canvas chrome.
///
/// <see cref="TopToolbarMode"/> chooses where the shared top-toolbar actor
/// lives: inline in the window body, floating over the canvas, or off.
///
/// <see cref="QueuePlacement"/> is separate because queue can remain its own
/// card even while the top toolbar floats or is inline. This lane owns the
/// policy seam; queue toolbar/card truth is consumed in the queue chrome lanes.
/// </summary>
public sealed record CanvasChromeRouting(TopToolbarMode TopToolbarMode, QueuePlacement QueuePlacement)
{
    public static CanvasChromeRouting FromLayoutConfig(IReadOnlyDictionary<string, object?> raw)
    {
        var rawTopToolbarMode = raw.TryGetValue("top_toolbar_mode", out var v) ? v : null;
        if (rawTopToolbarMode is null)
            rawTopToolbarMode = raw.TryGetValue("tools_layout", out var v2) ? v2 : "floating";
        var top = CoerceTopToolbarMode(rawTopToolbarMode);
        var queue = CoerceQueuePlacement(raw.TryGetValue("queue_placement", out var q) ? q : "card");
        if (top == TopToolbarMode.Off && queue == QueuePlacement.Toolbar)
            queue = QueuePlacement.Card;
        return new CanvasChromeRouting(top, queue);
    }

    public static CanvasChromeRouting FromLayoutConfig(JsonObject raw)
    {
        var rawTopToolbarMode = ReadString(raw, "top_toolbar_mode");
        if (rawTopToolbarMode is null)
            rawTopToolbarMode = ReadString(raw, "tools_layout") ?? "floating";
        var top = CoerceTopToolbarMode(rawTopToolbarMode);
        var queue = CoerceQueuePlacement(ReadString(raw, "queue_placement") ?? "card");
        if (top == TopToolbarMode.Off && queue == QueuePlacement.Toolbar)
            queue = QueuePlacement.Card;
        return new CanvasChromeRouting(top, queue);
    }

    public static TopToolbarMode CoerceTopToolbarMode(object? raw) => raw switch
    {
        "above" or "inline" => TopToolbarMode.Inline,
        "floating" => TopToolbarMode.Floating,
        "off" => TopToolbarMode.Off,
        _ => TopToolbarMode.Floating,
    };

    public static QueuePlacement CoerceQueuePlacement(object? raw) => raw switch
    {
        "toolbar" => QueuePlacement.Toolbar,
        "card" => QueuePlacement.Card,
        "off" => QueuePlacement.Off,
        _ => QueuePlacement.Card,
    };

    public static string LegacyToolsLayout(TopToolbarMode mode) => mode switch
    {
        TopToolbarMode.Inline => "above",
        TopToolbarMode.Floating => "floating",
        TopToolbarMode.Off => "off",
        _ => "floating",
    };

    private static string? ReadString(JsonObject raw, string key)
    {
        if (!raw.TryGetPropertyValue(key, out var value) || value is null) return null;
        return value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : value.ToString();
    }
}
