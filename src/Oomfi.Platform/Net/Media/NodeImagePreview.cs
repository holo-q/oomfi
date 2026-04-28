using Vibekit.Core.Render;

namespace Oomfi.Platform.Net.Media;

/// <summary>One decoded preview for a node-image pin: texture + source metadata.</summary>
public sealed class NodeImagePreview : IDisposable
{
    public required TextureRef texture;
    public required int    width;
    public required int    height;
    public required string imagePath;
    public required string folderType;

    public nint TextureId => texture.ImGuiId;

    public void Dispose() => texture.Dispose();
}
