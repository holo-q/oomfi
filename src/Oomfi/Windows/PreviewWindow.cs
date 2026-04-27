using System.Numerics;

using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;

using Vibekit.Core.Render;

namespace Oomfi.Windows;

/// <summary>
/// Preview window — centered media viewer + horizontal artifact strip for the
/// active workflow.
///
/// Image data flow:
///   1. App fetches result images via ComfyClient GET /view
///   2. JPEG bytes are decoded and uploaded to GL textures via TextureManager
///   3. ImageArtifactStore owns the live TextureRef per artifact / live preview
///   4. WorkflowTab/OomfiWorkspace own the artifact metadata + selection state
///   5. PreviewWindow reads workspace verbs to pick what to render this frame
///
/// This window is not the source of truth for artifacts. It reads the
/// workflow-scoped artifact list owned by WorkflowTab through OomfiWorkspace
/// so Bench, History, and the inline preview gallery observe the same timeline.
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

    private const float GALLERY_H = 80.0f;
    private const float THUMB_H   = 64.0f;

    private string? _lastDisplaySignature;

    public override string  Title => "Preview";
    public override string? Icon  => null;

    public PreviewWindow(OomfiApp app) : base(app) { }

    public override void GUI_Inside()
    {
        TraceDisplayTarget();

        Vec2  avail = ig.GetContentRegionAvail();
        float imgH  = MathF.Max(avail.Y - GALLERY_H - 4, 100.0f);

        ig.BeginChild("preview_main", new Vec2(0, imgH));
        GuiMainImage();
        ig.EndChild();

        ig.Separator();

        ig.BeginChild("gallery", new Vec2(0, 0), ImGuiChildFlags.AutoResizeY);
        GuiGallery();
        ig.EndChild();
    }

    /// <summary>
    /// Render the live preview when sampling, otherwise the workflow's selected
    /// display artifact. Texture lookup goes through ImageArtifactStore via
    /// <see cref="OomfiApp.GetLivePreviewTexture"/> / <see cref="OomfiApp.GetArtifactTexture"/>;
    /// metadata lives on WorkflowTab and is read through OomfiWorkspace.
    /// </summary>
    private void GuiMainImage()
    {
        WorkflowId? workflow = App.ActiveWorkflow;

        if (ActivePreviewTexture() is { } preview)
        {
            DrawCenteredImage(preview.ImGuiId, preview.Width, preview.Height);
            return;
        }

        ImageArtifact? entry = App.workspace.GetDisplayArtifact(workflow);
        if (entry is null)
        {
            GuiEmptyPlaceholder("No image");
            return;
        }

        TextureRef? texture = App.GetArtifactTexture(entry.artifact);
        if (texture is null || texture.IsDisposed || entry.height <= 0)
        {
            GuiEmptyPlaceholder("No image");
            return;
        }

        DrawCenteredImage(texture.ImGuiId, texture.Width, texture.Height);
    }

    private static void DrawCenteredImage(nint id, int width, int height)
    {
        if (id == 0 || width <= 0 || height <= 0)
        {
            GuiEmptyPlaceholder("No image");
            return;
        }

        Vec2  avail = ig.GetContentRegionAvail();
        Vec2  cur   = ig.GetCursorPos();
        float scale = MathF.Min(avail.X / width, avail.Y / height);
        if (scale <= 0.0f) scale = 1.0f;
        float drawW = width * scale;
        float drawH = height * scale;

        ig.SetCursorPos(new Vec2(
            cur.X + MathF.Max(0.0f, (avail.X - drawW) * 0.5f),
            cur.Y + MathF.Max(0.0f, (avail.Y - drawH) * 0.5f)));
        ig.Image(id, new Vec2(drawW, drawH));
    }

    private static void GuiEmptyPlaceholder(string text)
    {
        Vector2 avail = ig.GetContentRegionAvail();
        Vector2 cur   = ig.GetCursorPos();
        Vector2 tsz   = ig.CalcTextSize(text);
        ig.SetCursorPos(new Vec2(cur.X + (avail.X - tsz.X) * 0.5f,
            cur.Y + (avail.Y - tsz.Y) * 0.5f));
        ig.TextDisabled(text);
    }

    /// <summary>
    /// Horizontal strip of thumbnails for the active workflow's artifact list.
    /// Click a thumbnail to select it as the displayed artifact through the
    /// workspace verb (the same path HistoryUI's strip uses), so Bench/Preview
    /// agree on what's currently shown.
    /// </summary>
    private void GuiGallery()
    {
        WorkflowId?                  workflow = App.ActiveWorkflow;
        IReadOnlyList<ImageArtifact> entries  = App.workspace.GetEntriesForWorkflow(workflow);
        if (entries.Count == 0)
        {
            ig.TextDisabled("Artifacts will appear here");
            return;
        }

        ImageArtifact? selected   = App.workspace.GetDisplayArtifact(workflow);
        string?        selectedId = selected?.artifact;

        bool first = true;
        for (int i = 0; i < entries.Count; i++)
        {
            ImageArtifact entry   = entries[i];
            TextureRef?   texture = App.GetArtifactTexture(entry.artifact);
            if (texture is null || texture.IsDisposed || entry.height <= 0) continue;
            if (!first) ig.SameLine();
            first = false;

            float thumbW     = THUMB_H * (entry.width / Math.Max(1.0f, entry.height));
            bool  isSelected = selectedId == entry.artifact;
            if (isSelected) ig.PushStyleColor(ImGuiCol.Button, new Vec4(1.0f, 1.0f, 1.0f, 0.18f));
            if (ig.ImageButton(
                    $"##preview_thumb_{entry.artifact}",
                    texture.ImGuiId,
                    new Vec2(thumbW, THUMB_H)))
            {
                _log.TraceEvent(
                    "preview.thumbnail.click",
                    $"workflow={entry.workflow} artifact={entry.artifact} prompt={entry.prompt}");
                App.workspace.SelectArtifactEntry(entry);
            }
            if (isSelected) ig.PopStyleColor();
            if (ig.IsItemHovered())
            {
                string filename = string.IsNullOrEmpty(entry.filename)
                    ? $"{entry.width}x{entry.height}"
                    : entry.filename;
                ig.SetTooltip(filename);
            }
        }
    }

    private TextureRef? ActivePreviewTexture()
    {
        PromptId? prompt = App.workspace.GetLivePreviewPrompt(App.ActiveWorkflow);
        return prompt is { } promptId ? App.GetLivePreviewTexture(promptId) : null;
    }

    private void TraceDisplayTarget()
    {
        WorkflowId? workflow  = App.ActiveWorkflow;
        string      signature = ComputeDisplaySignature(workflow);
        string?     prev      = _lastDisplaySignature;
        if (prev == signature) return;

        _log.TraceTransition("preview.display.target", prev ?? "<none>", signature);
        _lastDisplaySignature = signature;
    }

    private string ComputeDisplaySignature(WorkflowId? workflow)
    {
        PromptId? prompt = App.workspace.GetLivePreviewPrompt(workflow);
        if (prompt is { } promptId && App.GetLivePreviewTexture(promptId) is not null)
            return $"preview:{promptId}";
        ImageArtifact? selected = App.workspace.GetDisplayArtifact(workflow);
        return selected is null ? "<none>" : $"artifact:{selected.artifact}";
    }
}
