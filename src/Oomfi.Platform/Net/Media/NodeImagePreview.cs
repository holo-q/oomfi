using Vibekit.Core.Render;

namespace Oomfi.Platform.Net.Media;

/// <summary>One decoded preview for a node-image pin: texture + source metadata.</summary>
public sealed class NodeImagePreview : IDisposable
{
    public required TextureRef Texture { get; set; }
    public required int    Width      { get; init; }
    public required int    Height     { get; init; }
    public required string ImagePath  { get; init; }
    public required string FolderType { get; init; }

    public nint TextureId => Texture.ImGuiId;

    public void Dispose() => Texture.Dispose();
}
