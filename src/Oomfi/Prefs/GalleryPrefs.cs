namespace Oomfi.Prefs;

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
public sealed class GalleryPrefs : Vibekit.Platform.Storage.Prefs
{
    /// <summary>
    /// Gallery scan directories. Demoted to field: plain data bag
    /// mutated in-place by settings UIs. SectionSerializer PascalCases
    /// the JSON key so existing saved prefs keep loading under the
    /// historical <c>"Paths"</c>.
    /// </summary>
    public List<string> paths = [];
}
