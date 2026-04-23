namespace Oomfi.Platform;

/// <summary>One decoded preview for a node-image pin: texture + source metadata.</summary>
public sealed class NodeImagePreview
{
    public required uint   TextureId  { get; set; }
    public required int    Width      { get; init; }
    public required int    Height     { get; init; }
    public required string ImagePath  { get; init; }
    public required string FolderType { get; init; }
}
