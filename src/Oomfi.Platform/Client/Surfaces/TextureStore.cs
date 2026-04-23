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

    private readonly IOutputHistorySurface                                                  outputHistory;
    private readonly Func<string?>                                                          activeWorkflowId;
    private          (string? PromptId, byte[] Data)?                                       pendingPreview;
    private readonly List<(string? PromptId, string? NodeId, byte[] Data, string Filename)> pendingImages = new();

    public TextureStore(IOutputHistorySurface outputHistory, Func<string?> activeWorkflowId)
    {
        this.outputHistory    = outputHistory ?? throw new ArgumentNullException(nameof(outputHistory));
        this.activeWorkflowId = activeWorkflowId ?? throw new ArgumentNullException(nameof(activeWorkflowId));
    }

    public void ClearState()
    {
        pendingPreview = null;
        pendingImages.Clear();
    }

    public void StageLivePreview(string? promptId, byte[] data) =>
        pendingPreview = (promptId, data);

    public void StageResultImage(string promptId, string nodeId, string filename, byte[] data) =>
        pendingImages.Add((promptId, nodeId, data, filename));

    public void Drain()
    {
        var pendingOutputCount = pendingImages.Count;
        using (trace.TraceSpan("oomfi.textures"))
        {
            using (trace.TraceSpan("oomfi.textures.preview"))
            {
                if (pendingPreview.HasValue)
                {
                    var (promptId, data)           = pendingPreview.Value;
                    pendingPreview                 = null;
                    var (textureId, width, height) = TextureLoading.ConvertJpegToTexture(data);
                    var workflowId   = WorkflowForPrompt(promptId) ?? activeWorkflowId();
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
                while (pendingImages.Count > 0)
                {
                    var (promptId, nodeId, data, filename) = pendingImages[0];
                    pendingImages.RemoveAt(0);
                    var (textureId, width, height) = TextureLoading.ConvertJpegToTexture(data);
                    var workflowId = WorkflowForPrompt(promptId) ?? activeWorkflowId();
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
        outputHistory.WorkflowForPrompt(promptId);

    private string? ActiveNodeForPrompt(string? promptId) =>
        outputHistory.ActiveNodeForPrompt(promptId);

    private void SetLivePreview(
        string workflowId,
        string? promptId,
        string? nodeId,
        int textureId,
        int width,
        int height,
        byte[] data)
    {
        outputHistory.RecordLivePreview(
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
        outputHistory.RecordOutput(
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
