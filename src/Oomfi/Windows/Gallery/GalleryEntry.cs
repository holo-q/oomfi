namespace Oomfi.Windows.Gallery;

/// <summary>
/// Single image discovered by the scanner.
///
/// Created on the scanner thread with only Path/Mtime/Filename populated.
/// Thumbnail state (TexId, ImgW, ImgH, HasWorkflow) is filled in lazily by
/// the <see cref="ThumbnailLoader"/> + GUI-thread drain.
/// </summary>
public sealed class GalleryEntry
{
    public required string Path     { get; init; }
    public required double Mtime    { get; init; }
    public required string Filename { get; init; }

    // Thumbnail state — managed on GUI thread only.
    public uint TexId { get; set; }
    public int  ImgW  { get; set; }
    public int  ImgH  { get; set; }

    /// <summary>Workflow metadata — null = not yet checked, true/false = checked.</summary>
    public bool? HasWorkflow { get; set; }

    /// <summary>Sentinel: true if thumbnail load was attempted and failed.</summary>
    public bool LoadFailed { get; set; }
}
