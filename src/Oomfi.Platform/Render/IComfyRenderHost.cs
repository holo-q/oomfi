namespace Oomfi.Platform;

/// <summary>
/// Typed app-owned seams used by <see cref="ComfyNodeRenderer"/>.
///
/// Oomfi.Platform cannot reference the desktop Oomfi assembly, so render
/// chrome asks for this narrow host contract instead of walking OomfiApp by
/// dotted-path reflection. NodeImageStore is handed to the delegate via
/// <see cref="ComfyNodeRenderer.BindImages"/> directly, so image-specific
/// methods no longer travel through this seam.
/// </summary>
public interface IComfyRenderHost
{
    NodeEditorWidget? ActiveEditorWidget { get; }
    float             ActiveCanvasZoom   { get; }

    void SyncPromptShortcutCapture();
    void ReleasePromptShortcutCapture();
    ComfyRenderImage? LatestOutputForNode(string nodeId);
    void RevealOutputEntry(ComfyRenderImage output, string target);
}

/// <summary>
/// Renderer-facing image payload, decoupled from Oomfi desktop history types.
/// The opaque source lets the host reveal the exact entry without platform
/// taking a dependency on the app assembly.
/// </summary>
public sealed record ComfyRenderImage(
    object Source,
    int Width,
    int Height,
    string Filename,
    IntPtr TextureId);
