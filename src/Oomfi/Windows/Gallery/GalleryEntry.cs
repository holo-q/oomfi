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
    public required string Path;
    public required double Mtime;
    public required string Filename;

    // Thumbnail state — managed on GUI thread only.
    public uint TexId;
    public int  ImgW;
    public int  ImgH;

    /// <summary>Workflow metadata — null = not yet checked, true/false = checked.</summary>
    public bool? HasWorkflow;

    /// <summary>Sentinel: true if thumbnail load was attempted and failed.</summary>
    public bool LoadFailed;
}
