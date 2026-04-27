using Oomfi.Platform.Ids;

using Vibekit.Core.Render;

namespace Oomfi.Platform.Net.Media;

/// <summary>
/// GUI-thread image staging for live previews and workflow artifacts.
///
/// ComfyNet emits server media bytes; this actor converts those bytes into
/// renderer textures through Vibekit's app-scoped TextureManager. It owns the
/// disposable texture refs while WorkflowTab keeps metadata/history only. It
/// does not fetch from ComfyUI, assign LoadImage node params, or own
/// gallery/picker state.
/// </summary>
public sealed class ImageArtifactStore : IDisposable
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.workflow_images");

    private readonly OomfiWorkspace _workspace;
    private readonly TextureManager _textures;
    private readonly object         _pendingLock = new();

    private          (PromptId? Prompt, byte[] Data)?                                   _pendingPreview;
    private readonly List<(PromptId Prompt, NodeId Node, ImageRef Image, byte[] Data)>  _pendingImages      = [];
    private readonly List<PromptId>                                                     _pendingRemovals    = [];
    private readonly List<PromptId>                                                     _pendingPreviewEnds = [];
    private readonly Dictionary<ArtifactId, TextureRef>                                 _artifactTextures   = new();
    private readonly Dictionary<PromptId, (WorkflowId Workflow, TextureRef Texture)>    _livePreviews       = new();
    private          bool                                                               _disposed;

    public ImageArtifactStore(OomfiWorkspace workspace, TextureManager textures)
    {
        _workspace = workspace;
        _textures  = textures;
    }

    public void ClearState()
    {
        lock (_pendingLock)
        {
            _pendingPreview = null;
            _pendingImages.Clear();
            _pendingRemovals.Clear();
            _pendingPreviewEnds.Clear();
        }

        foreach (TextureRef texture in _artifactTextures.Values)
            texture.Dispose();
        _artifactTextures.Clear();

        foreach (var preview in _livePreviews.Values)
            preview.Texture.Dispose();
        _livePreviews.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearState();
    }

    public void StageLivePreview(PromptId? prompt, byte[] data)
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingPreview = (prompt, data);
        }
    }

    public void StageResultImage(PromptId prompt, NodeId node, ImageRef image, byte[] data)
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingImages.Add((prompt, node, image, data));
        }
    }

    public void StagePromptRemoval(PromptId prompt)
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingRemovals.Add(prompt);
        }
    }

    public void StageLivePreviewEnd(PromptId prompt)
    {
        lock (_pendingLock)
        {
            if (_disposed) return;
            _pendingPreviewEnds.Add(prompt);
        }
    }

    public void Drain()
    {
        int pendingArtifactCount;
        lock (_pendingLock)
        {
            if (_disposed) return;
            pendingArtifactCount = _pendingImages.Count;
        }
        using (log.TraceSpan("oomfi.workflow_images"))
        {
            using (log.TraceSpan("oomfi.workflow_images.removals"))
            {
                while (true)
                {
                    PromptId prompt;
                    lock (_pendingLock)
                    {
                        if (_disposed || _pendingRemovals.Count == 0) break;
                        prompt = _pendingRemovals[0];
                        _pendingRemovals.RemoveAt(0);
                    }
                    _workspace.RemoveArtifactsForPrompt(prompt);
                    DiscardPrompt(prompt);
                }
            }

            using (log.TraceSpan("oomfi.workflow_images.preview"))
            {
                (PromptId? Prompt, byte[] Data)? pendingPreview;
                lock (_pendingLock)
                {
                    if (_disposed) return;
                    pendingPreview  = _pendingPreview;
                    _pendingPreview = null;
                }
                if (pendingPreview.HasValue)
                {
                    (PromptId? prompt, byte[] data) = pendingPreview.Value;
                    TextureRef   texture = _textures.CreateImage(data, "live_preview");
                    WorkflowTab? tab     = _workspace.GetTabForPrompt(prompt) ?? _workspace.Active;
                    if (tab is not null)
                    {
                        PromptId? resolvedPrompt = ResolvePreviewPrompt(tab, prompt);
                        if (resolvedPrompt is { } previewPrompt)
                            SetLivePreview(tab, previewPrompt, texture);
                        else
                            texture.Dispose();
                    } else
                    {
                        texture.Dispose();
                    }
                }
            }

            using (log.TraceSpan("oomfi.workflow_images.artifacts"))
            {
                while (true)
                {
                    (PromptId Prompt, NodeId Node, ImageRef Image, byte[] Data) pendingImage;
                    lock (_pendingLock)
                    {
                        if (_disposed || _pendingImages.Count == 0) break;
                        pendingImage = _pendingImages[0];
                        _pendingImages.RemoveAt(0);
                    }
                    (PromptId prompt, NodeId node, ImageRef image, byte[] data) = pendingImage;
                    TextureRef   texture = _textures.CreateImage(data, image.Filename);
                    WorkflowTab? tab     = _workspace.GetTabForPrompt(prompt) ?? _workspace.Active;
                    if (tab is not null)
                    {
                        ImageArtifact entry = _workspace.AddArtifact(
                            tab,
                            texture.Width,
                            texture.Height,
                            image,
                            prompt,
                            node);
                        RegisterArtifactTexture(entry, texture);
                        DiscardPrompt(prompt);
                    } else
                    {
                        texture.Dispose();
                    }
                }
            }

            using (log.TraceSpan("oomfi.workflow_images.preview_ends"))
            {
                while (true)
                {
                    PromptId prompt;
                    lock (_pendingLock)
                    {
                        if (_disposed || _pendingPreviewEnds.Count == 0) break;
                        prompt = _pendingPreviewEnds[0];
                        _pendingPreviewEnds.RemoveAt(0);
                    }
                    DiscardPrompt(prompt);
                }
            }
        }
        if (pendingArtifactCount > 0)
        {
            log.TraceEvent("workflow_images.artifacts.drained", $"count={pendingArtifactCount}");
        }
    }

    public TextureRef? GetArtifactTexture(ArtifactId artifact) =>
        !_disposed && _artifactTextures.TryGetValue(artifact, out TextureRef? texture) && !texture.IsDisposed
            ? texture
            : null;

    public TextureRef? GetLivePreviewTexture(PromptId prompt) =>
        !_disposed && _livePreviews.TryGetValue(prompt, out var preview) && !preview.Texture.IsDisposed
            ? preview.Texture
            : null;

    public void DiscardArtifact(ArtifactId artifact)
    {
        if (!_artifactTextures.Remove(artifact, out TextureRef? texture)) return;
        texture.Dispose();
    }

    public void DiscardPrompt(PromptId prompt)
    {
        if (!_livePreviews.Remove(prompt, out var preview)) return;
        preview.Texture.Dispose();
    }

    public void DiscardWorkflow(WorkflowId workflow)
    {
        foreach (KeyValuePair<PromptId, (WorkflowId Workflow, TextureRef Texture)> pair in _livePreviews.ToList())
        {
            PromptId prompt  = pair.Key;
            var      preview = pair.Value;
            if (preview.Workflow != workflow) continue;
            _livePreviews.Remove(prompt);
            preview.Texture.Dispose();
        }
    }

    private void RegisterArtifactTexture(ImageArtifact entry, TextureRef texture)
    {
        if (_artifactTextures.Remove(entry.artifact, out TextureRef? oldTexture))
            oldTexture.Dispose();
        _artifactTextures[entry.artifact] = texture;
    }

    private PromptId? ResolvePreviewPrompt(WorkflowTab tab, PromptId? prompt)
    {
        if (prompt is { IsEmpty: false } promptId) return promptId;
        return tab.GetLatestRunningPrompt();
    }

    private void SetLivePreview(WorkflowTab tab, PromptId prompt, TextureRef texture)
    {
        double createdAt = (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
        if (_livePreviews.Remove(prompt, out var oldPreview))
            oldPreview.Texture.Dispose();

        WorkflowId workflow = WorkflowId.From(tab.ID);
        _livePreviews[prompt] = (workflow, texture);
        _workspace.RecordLivePreview(tab, prompt, createdAt);
        log.TraceEvent("workflow.preview.set", $"workflow={workflow} prompt={prompt}");
    }
}
