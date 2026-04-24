namespace Oomfi.Platform;

/// <summary>
/// Typed app-owned seams used by <see cref="ComfyNodeRenderer"/>.
///
/// Oomfi.Platform cannot reference the desktop Oomfi assembly, so render
/// chrome asks for this narrow host contract instead of walking OomfiApp by
/// dotted-path reflection. Everything reachable through the live editor
/// widget (zoom, overlays, shortcut capture) is computed off
/// <see cref="ActiveEditorWidget"/> — this interface only carries the two
/// seams that touch app-scoped state the delegate can't see on its own:
/// the editor handle and the output-history bridge.
/// </summary>
public interface IComfyRenderHost
{
    NodeEditorWidget? ActiveEditorWidget { get; }
    ComfyRenderImage? LatestOutputForNode(string nodeId);
    void              RevealOutputEntry(ComfyRenderImage output, string target);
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
