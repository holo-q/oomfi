using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;

using Vibekit.Canvas.Windows;
using Vibekit.Core.Render;
using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>
/// Bench window — centered media viewer for the active workflow artifact.
///
/// Bench is intentionally thin. The interaction model belongs to vibekit's
/// media canvas substrate: screen-space backdrop, centered world-space image,
/// controller-owned pan/zoom/double-click fit. Oomfi's responsibility is only
/// selecting which workflow artifact is currently being shown.
///
/// Dependencies are passed explicitly at construction so the window never
/// reaches back into a concrete app shell — the workspace owns the artifact
/// timeline, the texture lookups are the ImageArtifactStore boundary, and
/// the History toolbar action is wired by the host shell.
/// </summary>
public sealed class BenchWindow : MediaCanvasWindow
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.bench");

    private readonly OomfiWorkspace                _workspace;
    private readonly Func<WorkflowId?>             _activeWorkflow;
    private readonly Func<ArtifactId, TextureRef?> _artifactTexture;
    private readonly Func<PromptId, TextureRef?>   _livePreviewTexture;
    private readonly Action?                       _openHistory;

    private string? _lastMediaSignature;

    public override string  Title      => "Bench";
    public override string? Icon       => null;
    public override string  StorageKey => "Bench";

    public BenchWindow(
        AppKit                         app,
        OomfiWorkspace                 workspace,
        Func<WorkflowId?>              activeWorkflow,
        Func<ArtifactId, TextureRef?>  artifactTexture,
        Func<PromptId, TextureRef?>    livePreviewTexture,
        Action?                        openHistory = null)
        : base(app)
    {
        _workspace          = workspace;
        _activeWorkflow     = activeWorkflow;
        _artifactTexture    = artifactTexture;
        _livePreviewTexture = livePreviewTexture;
        _openHistory        = openHistory;
    }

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
        nint texture = _artifactTexture(entry.artifact)?.ImGuiId ?? 0;
        return new ArtifactMediaEntry(entry, texture);
    }

    public override string? GetMediaSignature(IMediaEntry entry)
    {
        _ = entry;
        return GetMediaSignature(ActiveEntry());
    }

    private ImageArtifact? ActiveEntry()
    {
        WorkflowId? workflow = _activeWorkflow();
        return _workspace.GetDisplayArtifact(workflow);
    }


    private string? GetMediaSignature(ImageArtifact? entry)
    {
        _ = entry;
        WorkflowId? workflow = _activeWorkflow();
        if (workflow is not { } workflowId) return null;
        PromptId? preview = ActivePreviewPrompt();
        if (preview is { } prompt)
            return $"preview:{prompt}";
        ImageArtifact? selected = _workspace.GetDisplayArtifact(workflowId);
        return selected is null ? null : $"artifact:{selected.artifact}";
    }

    private void GUI_Toolbar()
    {
        GuiMediaToolbar();

        WorkflowId?                  workflow = _activeWorkflow();
        IReadOnlyList<ImageArtifact> entries  = _workspace.GetEntriesForWorkflow(workflow);
        if (entries.Count == 0) ig.BeginDisabled();

        ImageArtifact? current   = ActiveEntry();
        string?        currentId = current?.artifact;
        if (ig.Button("Prev"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow={workflow} current_artifact={currentId}");
            if (workflow is { } workflowId) _workspace.Activate(workflowId);
            _workspace.SelectArtifactRelative(1, workflow);
        }
        ig.SameLine();
        if (ig.Button("Next"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow={workflow} current_artifact={currentId}");
            _workspace.SelectArtifactRelative(-1, workflow);
        }

        if (entries.Count == 0) ig.EndDisabled();

        if (_openHistory is not null)
        {
            ig.SameLine();
            if (ig.Button("History"))
            {
                _log.TraceEvent(
                    "bench.toolbar.action",
                    $"action=open_history workflow={workflow}");
                _openHistory();
            }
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
        WorkflowId?  workflow  = _activeWorkflow();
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
            : _workspace[workflow]?.Name ?? "<missing>";
        _log.TraceEvent(
            "bench.media.target.detail",
            $"workflow={workflow} workflow_label={workflowLabel} " +
            $"artifact={entry?.artifact} prompt={entry?.prompt} node={entry?.node} " +
            $"live_preview={ActivePreviewPrompt()}");
        _lastMediaSignature = signature;
    }

    private PromptId? ActivePreviewPrompt()
    {
        PromptId? prompt = _workspace.GetLivePreviewPrompt(_activeWorkflow());
        return prompt is { } promptId && _livePreviewTexture(promptId) is not null
            ? promptId
            : null;
    }

    private TextureRef? ActivePreviewTexture()
    {
        PromptId? prompt = ActivePreviewPrompt();
        return prompt is { } promptId ? _livePreviewTexture(promptId) : null;
    }
}
