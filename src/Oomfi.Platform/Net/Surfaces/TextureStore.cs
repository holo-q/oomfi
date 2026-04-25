namespace Oomfi.Platform;

/// <summary>
/// Own GUI-thread texture staging for live previews and workflow outputs.
///
/// This actor is pure custody: bytes arrive from the async server lane,
/// then become GPU textures and output-history entries on the GUI thread.
/// It does not decide what files to open or what nodes should receive
/// images.
/// </summary>
public sealed class TextureStore
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.textures");

    private readonly NodeOutputStore _nodeOutputStore;
    // private readonly Func<string?>      _getActiveWorkflowID;
    // private readonly List<PendingOutput> _pendingImages = [];

    public void ClearState()
    {
        // _pendingPreview = null;
        // _pendingImages.Clear();
    }

    // public void StageLivePreview(string? promptId, byte[] data) =>
    //     _pendingPreview = new PendingPreview(promptId, data);
    //
    // public void StageResultImage(string promptId, string nodeId, string filename, byte[] data) =>
    //     _pendingImages.Add(new PendingOutput(promptId, nodeId, data, filename));

    public void Drain()
    {
        // int pendingOutputCount = _pendingImages.Count;
        using (log.TraceSpan("oomfi.textures"))
        {
            using (log.TraceSpan("oomfi.textures.preview"))
            {
                if (_pendingPreview.HasValue)
                {
                    (string? promptId, byte[] data)        = _pendingPreview.Value;
                    _pendingPreview                        = null;
                    (int textureId, int width, int height) = TextureLoading.ConvertJpegToTexture(data);
                    string? wid          = WorkflowForPrompt(promptId) ?? _getActiveWorkflowID();
                    string? activeNodeId = ActiveNodeForPrompt(promptId);
                    if (wid is not null)
                    {
                        SetLivePreview(wid, promptId, activeNodeId, textureId, width, height, data);
                    } else
                    {
                        TextureLoading.ReleaseTexture(textureId);
                    }
                }
            }

            using (log.TraceSpan("oomfi.textures.outputs"))
            {
                while (_pendingImages.Count > 0)
                {
                    (string? promptId, string? nodeId, byte[] data, string filename) = _pendingImages[0];
                    _pendingImages.RemoveAt(0);
                    (int textureId, int width, int height) = TextureLoading.ConvertJpegToTexture(data);
                    string? wid = WorkflowForPrompt(promptId) ?? _getActiveWorkflowID();
                    if (wid is not null)
                    {
                        AddOutput(
                            wid,
                            promptId,
                            nodeId,
                            textureId,
                            width,
                            height,
                            filename,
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
