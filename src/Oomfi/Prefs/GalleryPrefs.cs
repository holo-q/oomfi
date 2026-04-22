namespace Oomfi;

/// <summary>
/// App-wide Gallery config — scan directories shared across all layouts.
///
/// Per-instance view state (thumbnail size, sort order, label toggle)
/// lives in <c>GalleryWindowPrefs</c> under the active layout preset so
/// two Gallery instances in different layouts can diverge. This section
/// only persists the global scan paths.
///
/// Port of Python <c>oomfi.prefs.gallery_prefs.GalleryPrefs</c>.
/// Inherits <see cref="Prefs"/> so <c>PrefsRegistry.Get&lt;GalleryPrefs&gt;()</c>
/// satisfies its <c>where T : Prefs, new()</c> constraint.
/// </summary>
public sealed class GalleryPrefs : Prefs
{
    public List<string> Paths { get; set; } = [];
}
