namespace Oomfi.Platform.Render;

/// <summary>
/// ComfyUI node layout constants and sizing math.
///
/// Extracted from workflow.py and workflow_io.py to consolidate all
/// ComfyUI-specific visual/layout parameters in one place.
/// </summary>
public static class ComfyLayout
{
    /// <summary>
    /// Maps the top-level category (before the first '/') to an RGBA color.
    /// Mirrors the visual conventions from ComfyUI's web frontend.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Vec4> CategoryColors = new Dictionary<string, Vec4>
    {
        ["sampling"]     = new(0.26f, 0.42f, 0.56f, 1.0f), // steel blue — KSampler, etc.
        ["conditioning"] = new(0.55f, 0.35f, 0.22f, 1.0f), // warm brown — CLIP, prompts
        ["latent"]       = new(0.35f, 0.25f, 0.55f, 1.0f), // purple — VAE decode/encode
        ["loaders"]      = new(0.22f, 0.45f, 0.35f, 1.0f), // teal — model/checkpoint loaders
        ["image"]        = new(0.40f, 0.28f, 0.50f, 1.0f), // mauve — image processing
        ["mask"]         = new(0.30f, 0.45f, 0.30f, 1.0f), // forest green — mask ops
        ["advanced"]     = new(0.35f, 0.35f, 0.45f, 1.0f), // slate — advanced/internal
        ["_for_testing"] = new(0.21f, 0.33f, 0.47f, 1.0f)  // test nodes
    };

    // ── Missing-node constants ────────────────────────────────────────────

    public static readonly Vec4  MissingNodeColor      = new(0.62f, 0.18f, 0.16f, 1.0f);
    public static readonly Vec2  MissingNodeBaseSize   = new(220.0f, 72.0f);
    public const           float MISSING_NODE_ROW_H       = 28.0f;
    public const           float MISSING_NODE_WIDGET_ROW_H = 34.0f;
    public const           float MISSING_NODE_OUTPUT_ROW_H = 24.0f;
    public const           float MISSING_NODE_WIDGET_W    = 168.0f;
    public const           float MISSING_NODE_PIN_W       = 12.0f;
    public const           float MISSING_NODE_COL_GAP     = 40.0f;

    /// <summary>
    /// Look up header color for a ComfyUI category string. Tries the full
    /// category, then progressively shorter prefixes (e.g. 'sampling/custom'
    /// -> 'sampling'), matching the first hit.
    /// </summary>
    public static Vec4? GetCategoryColor(string category)
    {
        string cat = category.ToLowerInvariant();
        while (cat.Length > 0)
        {
            if (CategoryColors.TryGetValue(cat, out Vec4 c)) return c;
            int slash = cat.LastIndexOf('/');
            cat = slash >= 0 ? cat[..slash] : "";
        }
        return null;
    }

    /// <summary>
    /// Stable minimum size for synthesized missing-node types.
    ///
    /// Missing nodes must not rely on the editor body's auto-resize path.
    /// When a workflow references a node the server does not provide, we
    /// only have the serialized workflow structure to render. Giving those
    /// nodes an explicit, deterministic size avoids the child-window width
    /// creep seen on pinless / widgetless placeholders while still leaving
    /// enough room for virtual pins and widget readouts.
    ///
    /// TODO[integration]: NodeDef (W9) — pin definitions needed to
    /// compute label widths.
    /// </summary>
    public static Vec2 CalcFallbackNodeSize(object tdef) => MissingNodeBaseSize;
}
