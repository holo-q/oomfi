namespace Oomfi.Platform;

/// <summary>
/// Typed app-owned seams used by <see cref="ComfyNodeRenderDelegate"/>.
///
/// Oomfi.Platform cannot reference the desktop Oomfi assembly, so render
/// chrome asks for this narrow host contract instead of walking OomfiApp by
/// dotted-path reflection.
/// </summary>
public interface IComfyRenderHost // TODO look at what we actually need from OomfiApp and provide those managers instead
{
    NodeEditorWidget? ActiveEditorWidget { get; }
    float             ActiveCanvasZoom   { get; }
    NodeImageStore?   NodeImages         { get; }

    void SyncPromptShortcutCapture();
    void ReleasePromptShortcutCapture();
    void AssignGalleryEntry(string nodeId, string pinName, int dragId);
    void OpenNodeImagePicker(string nodeId, string pinName);
    ComfyRenderImage? PreviewNodeImage(string imagePath, string folderType);
    void RequestNodeImagePreview(string imagePath, string folderType);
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
