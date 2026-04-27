namespace Oomfi.Platform.Net.Media;

/// <summary>Image bytes staged for conversion to a <see cref="NodeImagePreview"/>.</summary>
public sealed record PendingNodeImagePreview(string ImagePath, string FolderType, byte[] ImageBytes);
