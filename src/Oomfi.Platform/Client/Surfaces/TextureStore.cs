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
    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.textures");

    private readonly IOutputHistorySurface                                                  _outputHistory;
    private readonly Func<string?>                                                          _activeWorkflowId;
    private          (string? PromptId, byte[] Data)?                                       _pendingPreview;
    private readonly List<(string? PromptId, string? NodeId, byte[] Data, string Filename)> _pendingImages = new();

    public TextureStore(IOutputHistorySurface outputHistory, Func<string?> activeWorkflowId)
    {
        _outputHistory    = outputHistory ?? throw new ArgumentNullException(nameof(outputHistory));
        _activeWorkflowId = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
    }

    public void ClearState()
    {
        _pendingPreview = null;
        _pendingImages.Clear();
    }

    public void StageLivePreview(string? promptId, byte[] data) =>
        _pendingPreview = (promptId, data);

    public void StageResultImage(string promptId, string nodeId, string filename, byte[] data) =>
        _pendingImages.Add((promptId, nodeId, data, filename));

    public void Drain()
    {
        var pendingOutputCount = _pendingImages.Count;
        using (trace.TraceSpan("oomfi.textures"))
        {
            using (trace.TraceSpan("oomfi.textures.preview"))
            {
                if (_pendingPreview.HasValue)
                {
                    (var promptId, var data)               = _pendingPreview.Value;
                    _pendingPreview                        = null;
                    (var textureId, var width, var height) = TextureLoading.ConvertJpegToTexture(data);
                    var workflowId   = WorkflowForPrompt(promptId) ?? _activeWorkflowId();
                    var activeNodeId = ActiveNodeForPrompt(promptId);
                    if (workflowId is not null)
                    {
                        SetLivePreview(
                            workflowId,
                            promptId,
                            activeNodeId,
                            textureId,
                            width,
                            height,
                            data);
                    }
                    else
                    {
                        TextureLoading.ReleaseTexture(textureId);
                    }
                }
            }

            using (trace.TraceSpan("oomfi.textures.outputs"))
            {
                while (_pendingImages.Count > 0)
                {
                    (var promptId, var nodeId, var data, var filename) = _pendingImages[0];
                    _pendingImages.RemoveAt(0);
                    (var textureId, var width, var height) = TextureLoading.ConvertJpegToTexture(data);
                    var workflowId = WorkflowForPrompt(promptId) ?? _activeWorkflowId();
                    if (workflowId is not null)
                    {
                        AddOutput(
                            workflowId,
                            promptId,
                            nodeId,
                            textureId,
                            width,
                            height,
                            filename,
                            data);
                    }
                    else
                    {
                        TextureLoading.ReleaseTexture(textureId);
                    }
                }
            }
        }
        if (pendingOutputCount > 0)
        {
            trace.TraceEvent("textures.outputs.drained", $"count={pendingOutputCount}");
        }
    }

    private string? WorkflowForPrompt(string? promptId) =>
        _outputHistory.WorkflowForPrompt(promptId);

    private string? ActiveNodeForPrompt(string? promptId) =>
        _outputHistory.ActiveNodeForPrompt(promptId);

    private void SetLivePreview(
        string workflowId,
        string? promptId,
        string? nodeId,
        int textureId,
        int width,
        int height,
        byte[] data)
    {
        _outputHistory.RecordLivePreview(
            workflowId,
            textureId,
            width,
            height,
            promptId,
            nodeId,
            data);
    }

    private void AddOutput(
        string workflowId,
        string? promptId,
        string? nodeId,
        int textureId,
        int width,
        int height,
        string filename,
        byte[] data)
    {
        _outputHistory.RecordOutput(
            workflowId,
            textureId,
            width,
            height,
            filename,
            promptId,
            nodeId,
            data);
    }
}
