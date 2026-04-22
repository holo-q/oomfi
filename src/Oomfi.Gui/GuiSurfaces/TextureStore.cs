namespace Oomfi.Gui.GuiSurfaces;

/// <summary>
/// Own GUI-thread texture staging for live previews and workflow outputs.
///
/// This actor is pure custody: bytes arrive from the async server lane,
/// then become GPU textures and output-history entries on the GUI thread.
/// It does not decide what files to open or what nodes should receive
/// images.
///
/// TODO[integration]: WorkflowOutputHistory (W14), texture_loading helpers
/// (convert_jpeg_to_texture / release_texture — likely Vibekit.Render).
/// </summary>
public sealed class TextureStore
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.textures");

    private readonly object _outputHistory;
    private readonly Func<string?> _activeWorkflowId;
    private (string? PromptId, byte[] Data)? _pendingPreview;
    private readonly List<(string? PromptId, string? NodeId, byte[] Data, string Filename)> _pendingImages = new();

    public TextureStore(object outputHistory, Func<string?> activeWorkflowId)
    {
        _outputHistory = outputHistory;
        _activeWorkflowId = activeWorkflowId;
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
        // TODO[integration]: convert JPEGs, call OutputHistory.set_live_preview / add_output,
        // release orphaned textures when workflow scope vanishes.
        if (_pendingPreview.HasValue) _pendingPreview = null;
        _pendingImages.Clear();
    }
}
