using System.Numerics;

namespace Oomfi;

/// <summary>
/// Preview window — displays execution result images and live sampling previews.
///
/// Image data flow:
///   1. App fetches result images via ComfyClient GET /view
///   2. JPEG bytes are decoded and uploaded to GL texture via TexturePool
///   3. SetImage() is called with the resulting texture ID + dimensions
///   4. During sampling, WS binary frames arrive as live previews via SetPreview()
///   5. Gallery accumulates completed results for quick revisiting
///
/// This window is no longer the source of truth for results. It reads the shared
/// workflow-scoped output history owned by OomfiApp so Bench and Gallery history
/// mode can observe the same output timeline.
///
/// Layout:
///   ┌─────────────────────────────┐
///   │                             │
///   │     Main image (centered,   │
///   │     aspect-ratio preserved) │
///   │                             │
///   ├─────────────────────────────┤
///   │ [thumb] [thumb] [thumb] ... │
///   └─────────────────────────────┘
/// </summary>
public sealed class PreviewWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.preview");

    private string? _lastDisplaySignature;

    public override string  Title => "Preview";
    public override string? Icon  => null;

    public PreviewWindow(OomfiApp app) : base(app) { }

    /// <summary>Main content: large image area + gallery strip at the bottom.</summary>
    public override void GUI_Inside()
    {
        Vec2     avail     = ig.GetContentRegionAvail();
        const float GALLERY_H = 80.0f;

        float imgH = MathF.Max(avail.Y - GALLERY_H - 4, 100.0f);
        ig.BeginChild("preview_main", new Vec2(0, imgH));
        GuiMainImage();
        ig.EndChild();

        ig.Separator();

        ig.BeginChild("gallery", new Vec2(0, 0), ImGuiChildFlags.AutoResizeY);
        GuiGallery();
        ig.EndChild();
    }

    /// <summary>
    /// Render the main image, centered and fit-to-view. During active sampling,
    /// the live preview texture is shown instead of the last completed result.
    /// </summary>
    private void GuiMainImage()
    {
        // TODO[integration]: read active WorkflowTab display output through OomfiWorkspace.
        GuiEmptyPlaceholder();
    }

    /// <summary>Centered 'No image' text when nothing has been generated yet.</summary>
    private static void GuiEmptyPlaceholder()
    {
        Vector2      avail = ig.GetContentRegionAvail();
        Vector2      cur   = ig.GetCursorPos();
        const string TEXT  = "No image";
        Vector2      tsz   = ig.CalcTextSize(TEXT);
        ig.SetCursorPos(new Vec2(cur.X + (avail.X - tsz.X) * 0.5f,
            cur.Y + (avail.Y - tsz.Y) * 0.5f));
        ig.TextDisabled(TEXT);
    }

    /// <summary>
    /// Horizontal strip of thumbnail images from recent results.
    /// Click a thumbnail to make it the main image.
    /// </summary>
    private void GuiGallery()
    {
        // TODO[integration]: render active WorkflowTab output entries via OomfiWorkspace.
        ig.TextDisabled("Results will appear here");
    }
}
