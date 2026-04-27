using System.Text.Json.Nodes;

namespace Oomfi.Chrome;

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
    public static CanvasChromeRouting FromLayoutConfig(JsonObject raw)
    {
        string? rawTopToolbarMode = ReadString(raw, "top_toolbar_mode");
        if (rawTopToolbarMode is null)
            rawTopToolbarMode = ReadString(raw, "tools_layout") ?? "floating";
        TopToolbarMode top   = CoerceTopToolbarMode(rawTopToolbarMode);
        QueuePlacement queue = CoerceQueuePlacement(ReadString(raw, "queue_placement") ?? "card");
        if (top == TopToolbarMode.Off && queue == QueuePlacement.Toolbar)
            queue = QueuePlacement.Card;
        return new CanvasChromeRouting(top, queue);
    }

    public static TopToolbarMode CoerceTopToolbarMode(string? raw) => raw switch
    {
        "above" or "inline" => TopToolbarMode.Inline,
        "floating"          => TopToolbarMode.Floating,
        "off"               => TopToolbarMode.Off,
        var _               => TopToolbarMode.Floating
    };

    public static QueuePlacement CoerceQueuePlacement(string? raw) => raw switch
    {
        "toolbar" => QueuePlacement.Toolbar,
        "card"    => QueuePlacement.Card,
        "off"     => QueuePlacement.Off,
        var _     => QueuePlacement.Card
    };

    public static string LegacyToolsLayout(TopToolbarMode mode) => mode switch
    {
        TopToolbarMode.Inline   => "above",
        TopToolbarMode.Floating => "floating",
        TopToolbarMode.Off      => "off",
        var _                   => "floating"
    };

    private static string? ReadString(JsonObject raw, string key)
    {
        if (!raw.TryGetPropertyValue(key, out JsonNode? value) || value is null) return null;
        return value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : value.ToString();
    }
}
