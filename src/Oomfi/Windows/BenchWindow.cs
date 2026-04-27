using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;

using Vibekit.Canvas.Windows;
using Vibekit.Core.Render;

namespace Oomfi.Windows;

/// <summary>
/// Bench window — centered media viewer for the active workflow artifact.
///
/// Bench is intentionally thin. The interaction model belongs to vibekit's
/// media canvas substrate: screen-space backdrop, centered world-space image,
/// controller-owned pan/zoom/double-click fit. Oomfi's responsibility is only
/// selecting which workflow artifact is currently being shown.
/// </summary>
public sealed class BenchWindow : MediaCanvasWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.bench");

    private string? _lastMediaSignature;

    public override string  Title => "Bench";
    public override string? Icon  => null;

    public BenchWindow(OomfiApp app) : base(app) { }

    public override void GUI_Inside()
    {
        TraceMediaTarget();
        GuiGizmoButton();
        GUI_Toolbar();
        GuiCanvasFrame();
    }

    public override IMediaEntry? GetMediaEntry()
    {
        if (ActivePreviewTexture() is { } preview)
            return new PreviewMediaEntry(preview);
        ImageArtifact? entry = ActiveEntry();
        if (entry is null) return null;
        nint texture = App.GetArtifactTexture(entry.artifact)?.ImGuiId ?? 0;
        return new ArtifactMediaEntry(entry, texture);
    }

    public override string? GetMediaSignature(IMediaEntry entry)
    {
        _ = entry;
        return GetMediaSignature(ActiveEntry());
    }

    private ImageArtifact? ActiveEntry()
    {
        WorkflowId? workflow = App.ActiveWorkflow;
        return App.workspace.GetDisplayArtifact(workflow);
    }


    private string? GetMediaSignature(ImageArtifact? entry)
    {
        _ = entry;
        WorkflowId? workflow = App.ActiveWorkflow;
        if (workflow is not { } workflowId) return null;
        PromptId? preview = ActivePreviewPrompt();
        if (preview is { } prompt)
            return $"preview:{prompt}";
        ImageArtifact? selected = App.workspace.GetDisplayArtifact(workflowId);
        return selected is null ? null : $"artifact:{selected.artifact}";
    }

    private void GUI_Toolbar()
    {
        GuiMediaToolbar();

        WorkflowId?               workflow = App.ActiveWorkflow;
        IReadOnlyList<ImageArtifact> entries  = App.workspace.GetEntriesForWorkflow(workflow);
        if (entries.Count == 0) ig.BeginDisabled();

        ImageArtifact? current   = ActiveEntry();
        string?     currentId = current?.artifact;
        if (ig.Button("Prev"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow={workflow} current_artifact={currentId}");
            if (workflow is { } workflowId) App.workspace.Activate(workflowId);
            App.workspace.SelectArtifactRelative(1, workflow);
        }
        ig.SameLine();
        if (ig.Button("Next"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow={workflow} current_artifact={currentId}");
            App.workspace.SelectArtifactRelative(-1, workflow);
        }

        if (entries.Count == 0) ig.EndDisabled();

        ig.SameLine();
        if (ig.Button("History"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=open_history workflow={workflow}");
            App.OpenWindow(App.history);
        }

        ig.Separator();
    }

    private readonly struct ArtifactMediaEntry : IMediaEntry
    {
        private readonly ImageArtifact _entry;
        private readonly nint       _texture;

        public ArtifactMediaEntry(ImageArtifact entry, nint texture)
        {
            _entry   = entry;
            _texture = texture;
        }

        public nint TextureId => _texture;
        public int  Width     => _entry.width;
        public int  Height    => _entry.height;
    }

    private readonly struct PreviewMediaEntry : IMediaEntry
    {
        private readonly TextureRef _texture;

        public PreviewMediaEntry(TextureRef texture)
        {
            _texture = texture;
        }

        public nint TextureId => _texture.ImGuiId;
        public int  Width     => _texture.Width;
        public int  Height    => _texture.Height;
    }

    // TRACING
    // ----------------------------------------

    private void TraceMediaTarget()
    {
        WorkflowId?  workflow  = App.ActiveWorkflow;
        ImageArtifact?  entry     = ActiveEntry();
        string?      signature = GetMediaSignature(entry);
        string?      prev      = _lastMediaSignature;
        if (prev == signature) return;

        _log.TraceTransition(
            "bench.media.target",
            prev ?? "<none>",
            signature ?? "<none>");
        string workflowLabel = workflow is null
            ? "<none>"
            : App.workspace[workflow]?.Name ?? "<missing>";
        _log.TraceEvent(
            "bench.media.target.detail",
            $"workflow={workflow} workflow_label={workflowLabel} " +
            $"artifact={entry?.artifact} prompt={entry?.prompt} node={entry?.node} " +
            $"live_preview={ActivePreviewPrompt()}");
        _lastMediaSignature = signature;
    }

    private PromptId? ActivePreviewPrompt()
    {
        PromptId? prompt = App.workspace.GetLivePreviewPrompt(App.ActiveWorkflow);
        return prompt is { } promptId && App.GetLivePreviewTexture(promptId) is not null
            ? promptId
            : null;
    }

    private TextureRef? ActivePreviewTexture()
    {
        PromptId? prompt = ActivePreviewPrompt();
        return prompt is { } promptId ? App.GetLivePreviewTexture(promptId) : null;
    }
}
