namespace Oomfi.Platform.Render;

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
