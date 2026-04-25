using Oomfi;

namespace Oomfi.Platform;

/// <summary>
/// Own GUI-thread texture staging for live previews and workflow outputs.
///
/// This actor is pure custody: bytes arrive from the async server lane,
/// then become GPU textures on the GUI thread. Workflow-local output/run
/// state lives on WorkflowTab and is routed through OomfiWorkspace; this
/// class only chooses the target tab from prompt ownership or the active tab.
/// </summary>
public sealed class TextureStore
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.textures");

    private readonly OomfiWorkspace _workspace;
    private readonly object         _pendingLock = new();

    private (string? PromptId, byte[] Data)? _pendingPreview;
    private readonly List<(string? PromptId, string? NodeId, byte[] Data, string Filename)> _pendingImages = [];
    private readonly List<TextureId> _pendingRelease = [];

    public TextureStore(OomfiWorkspace workspace)
    {
        _workspace = workspace;
    }

    public void ClearState()
    {
        lock (_pendingLock)
        {
            _pendingPreview = null;
            _pendingImages.Clear();
        }
    }

    public void StageLivePreview(string? promptId, byte[] data)
    {
        lock (_pendingLock)
            _pendingPreview = (promptId, data);
    }

    public void StageResultImage(string promptId, string nodeId, string filename, byte[] data)
    {
        lock (_pendingLock)
            _pendingImages.Add((promptId, nodeId, data, filename));
    }

    public void Release(NodeOutput? entry)
    {
        if (entry is null || entry.texture.IsNone) return;
        lock (_pendingLock)
            _pendingRelease.Add(entry.texture);
    }

    public void Release(IEnumerable<NodeOutput> entries)
    {
        foreach (NodeOutput entry in entries)
            Release(entry);
    }

    public void Drain()
    {
        int pendingOutputCount;
        lock (_pendingLock)
            pendingOutputCount = _pendingImages.Count;
        using (log.TraceSpan("oomfi.textures"))
        {
            using (log.TraceSpan("oomfi.textures.release"))
            {
                while (true)
                {
                    TextureId texture;
                    lock (_pendingLock)
                    {
                        if (_pendingRelease.Count == 0) break;
                        texture = _pendingRelease[0];
                        _pendingRelease.RemoveAt(0);
                    }
                    TextureLoading.ReleaseTexture(texture);
                }
            }

            using (log.TraceSpan("oomfi.textures.preview"))
            {
                (string? PromptId, byte[] Data)? pendingPreview;
                lock (_pendingLock)
                {
                    pendingPreview = _pendingPreview;
                    _pendingPreview = null;
                }
                if (pendingPreview.HasValue)
                {
                    (string? promptId, byte[] data)        = pendingPreview.Value;
                    (int textureId, int width, int height) = TextureLoading.ConvertJpegToTexture(data);
                    PromptId? prompt = PromptId.FromNullable(promptId);
                    WorkflowTab? tab = _workspace.TabForPrompt(prompt) ?? _workspace.Active;
                    NodeId? activeNode = _workspace.GetRun(prompt)?.activeNode;
                    if (tab is not null)
                    {
                        Release(tab.livePreview);
                        _workspace.SetLivePreview(
                            tab,
                            TextureId.From(textureId),
                            width,
                            height,
                            prompt,
                            activeNode,
                            data);
                    } else
                    {
                        TextureLoading.ReleaseTexture(textureId);
                    }
                }
            }

            using (log.TraceSpan("oomfi.textures.outputs"))
            {
                while (true)
                {
                    (string? promptId, string? nodeId, byte[] data, string filename) pendingImage;
                    lock (_pendingLock)
                    {
                        if (_pendingImages.Count == 0) break;
                        pendingImage = _pendingImages[0];
                        _pendingImages.RemoveAt(0);
                    }
                    (string? promptId, string? nodeId, byte[] data, string filename) = pendingImage;
                    (int textureId, int width, int height) = TextureLoading.ConvertJpegToTexture(data);
                    PromptId? prompt = PromptId.FromNullable(promptId);
                    WorkflowTab? tab = _workspace.TabForPrompt(prompt) ?? _workspace.Active;
                    if (tab is not null)
                    {
                        Release(tab.livePreview);
                        _workspace.AddOutput(
                            tab,
                            TextureId.From(textureId),
                            width,
                            height,
                            filename,
                            prompt,
                            NodeId.FromNullable(nodeId),
                            data);
                    } else
                    {
                        TextureLoading.ReleaseTexture(textureId);
                    }
                }
            }
        }
        if (pendingOutputCount > 0)
        {
            log.TraceEvent("textures.outputs.drained", $"count={pendingOutputCount}");
        }
    }

}
