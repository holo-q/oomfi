namespace Oomfi.Windows.Gallery;

/// <summary>
/// Per-instance Gallery window prefs — travels with the layout preset.
///
/// The app-wide GalleryPrefs still owns the scan directory list (paths)
/// since that's a user-global setting. View state — thumbnail size, sort
/// order, label visibility — belongs to the window instance so different
/// layouts can show the same gallery differently without stepping on each
/// other.
///
/// <see cref="ThumbnailSize"/> is pixels per tile side (64–256).
/// <see cref="SortOrder"/> is one of 'newest' | 'oldest' | 'name_asc' | 'name_desc'.
///
/// TODO: thread this through GalleryWindow's BaseWindow&lt;GalleryWindowPrefs,
/// OomfiApp&gt; (not yet migrated) so the state persists per layout preset.
/// </summary>
public sealed class GalleryWindowPrefs
{
    public int    ThumbnailSize { get; set; } = 128;
    public string SortOrder     { get; set; } = "newest";
    public bool   ShowFilenames { get; set; } = true;
}
