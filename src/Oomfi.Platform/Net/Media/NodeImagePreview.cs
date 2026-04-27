using Vibekit.Core.Render;

namespace Oomfi.Platform.Net.Media;

/// <summary>One decoded preview for a node-image pin: texture + source metadata.</summary>
public sealed class NodeImagePreview : IDisposable
{
    public required TextureRef Texture;
    public required int    Width;
    public required int    Height;
    public required string ImagePath;
    public required string FolderType;

    public nint TextureId => Texture.ImGuiId;

    public void Dispose() => Texture.Dispose();
}
