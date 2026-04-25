using Vibekit.Core.Render;

namespace Oomfi.Platform;

/// <summary>
/// GUI-thread image staging for live previews and workflow outputs.
///
/// ComfyNet emits server media bytes; this actor converts those bytes into
/// renderer textures through Vibekit's app-scoped TextureManager and attaches
/// the resulting disposable refs to the owning WorkflowTab. It does not fetch
/// from ComfyUI, assign LoadImage node params, or own gallery/picker state.
/// </summary>
public sealed class WorkflowOutputImages
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.workflow_images");

    private readonly OomfiWorkspace _workspace;
    private readonly TextureManager _textures;
    private readonly object         _pendingLock = new();

    private (PromptId? Prompt, NodeId? Node, byte[] Data)? _pendingPreview;
    private readonly List<(PromptId Prompt, NodeId Node, byte[] Data, string Filename)> _pendingImages = [];
    private readonly List<PromptId> _pendingRemovals = [];

    public WorkflowOutputImages(OomfiWorkspace workspace, TextureManager textures)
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
            }
    }

    public void StageLivePreview(PromptId? prompt, NodeId? node, byte[] data)
    {
        lock (_pendingLock)
            _pendingPreview = (prompt, node, data);
    }

    public void StageResultImage(PromptId prompt, NodeId node, string filename, byte[] data)
    {
        lock (_pendingLock)
            _pendingImages.Add((prompt, node, data, filename));
    }

    public void StagePromptRemoval(PromptId prompt)
    {
        lock (_pendingLock)
            _pendingRemovals.Add(prompt);
    }

    public void Drain()
    {
        int pendingOutputCount;
        lock (_pendingLock)
            pendingOutputCount = _pendingImages.Count;
        using (log.TraceSpan("oomfi.workflow_images"))
        {
            using (log.TraceSpan("oomfi.workflow_images.removals"))
            {
                while (true)
                {
                    PromptId prompt;
                    lock (_pendingLock)
                    {
                        if (_pendingRemovals.Count == 0) break;
                        prompt = _pendingRemovals[0];
                        _pendingRemovals.RemoveAt(0);
                    }
                    _workspace.RemoveEntriesForPrompt(prompt);
                }
            }

            using (log.TraceSpan("oomfi.workflow_images.preview"))
            {
                (PromptId? Prompt, NodeId? Node, byte[] Data)? pendingPreview;
                lock (_pendingLock)
                {
                    pendingPreview = _pendingPreview;
                    _pendingPreview = null;
                }
                if (pendingPreview.HasValue)
                {
                    (PromptId? prompt, NodeId? node, byte[] data) = pendingPreview.Value;
                    TextureRef texture = _textures.CreateImage(data, "live_preview");
                    WorkflowTab? tab = _workspace.TabForPrompt(prompt) ?? _workspace.Active;
                    if (tab is not null)
                    {
                        _workspace.SetLivePreview(
                            tab,
                            texture,
                            texture.Width,
                            texture.Height,
                            prompt,
                            node ?? _workspace.GetRun(prompt)?.activeNode,
                            data);
                    } else
                    {
                        texture.Dispose();
                    }
                }
            }

            using (log.TraceSpan("oomfi.workflow_images.outputs"))
            {
                while (true)
                {
                    (PromptId Prompt, NodeId Node, byte[] Data, string Filename) pendingImage;
                    lock (_pendingLock)
                    {
                        if (_pendingImages.Count == 0) break;
                        pendingImage = _pendingImages[0];
                        _pendingImages.RemoveAt(0);
                    }
                    (PromptId prompt, NodeId node, byte[] data, string filename) = pendingImage;
                    TextureRef texture = _textures.CreateImage(data, filename);
                    WorkflowTab? tab = _workspace.TabForPrompt(prompt) ?? _workspace.Active;
                    if (tab is not null)
                    {
                        _workspace.AddOutput(
                            tab,
                            texture,
                            texture.Width,
                            texture.Height,
                            filename,
                            prompt,
                            node,
                            data);
                    } else
                    {
                        texture.Dispose();
                    }
                }
            }
        }
        if (pendingOutputCount > 0)
        {
            log.TraceEvent("workflow_images.outputs.drained", $"count={pendingOutputCount}");
        }
    }
}
