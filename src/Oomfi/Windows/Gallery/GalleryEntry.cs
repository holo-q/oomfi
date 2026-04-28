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
    public required string path;
    public required double mtime;
    public required string filename;

    // Thumbnail state — managed on GUI thread only.
    public uint texId;
    public int  imgW;
    public int  imgH;

    /// <summary>Workflow metadata — null = not yet checked, true/false = checked.</summary>
    public bool? hasWorkflow;

    /// <summary>Sentinel: true if thumbnail load was attempted and failed.</summary>
    public bool loadFailed;
}
