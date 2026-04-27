using System.Runtime.InteropServices;

namespace Oomfi.Prefs;

/// <summary>
/// Keybind overrides — only user customizations are stored. Absent keys
/// fall back to defaults from OmfiKeys.
///
/// Port of Python <c>oomfi.prefs.keybind_prefs.KeybindPrefs</c>. The
/// override value is modeled as <c>string?</c> here (Python's
/// <c>str | list[str] | None</c> collapses once the keybind chord
/// grammar is formalized — a single chord string is the common shape,
/// and a null entry explicitly clears the binding).
///
/// TODO[integration]: Python's override value type is <c>str | list[str] | None</c>.
/// Once the vibekit KeybindStore merge logic lands in C# the value type
/// should widen to a union (or a <c>KeybindOverride</c> record) that
/// accommodates chord lists. For now single-string chords cover every
/// ported call site.
/// </summary>
public sealed class KeybindPrefs : Vibekit.Platform.Storage.Prefs
{
    /// <summary>
    /// User chord overrides keyed by action id. Null value = user explicitly
    /// cleared the binding. Demoted from property to field because this is a
    /// data bag (callers mutate in-place via <c>overrides[key] = ...</c>),
    /// not a control lever. SectionSerializer PascalCases the JSON key so
    /// saved prefs still round-trip under the historical <c>"Overrides"</c>.
    /// </summary>
    public Dictionary<string, string?> overrides = [];

    /// <summary>
    /// First-run chord presentation style. Defaults to <c>"vim"</c> on Linux
    /// (power-user audience already speaks <c>c-s</c>) and <c>"short"</c>
    /// elsewhere. Matches Python's <c>_default_keybind_display_style</c>.
    /// </summary>
    public string DisplayStyle { get; set; } = DefaultDisplayStyle();

    private static string DefaultDisplayStyle() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "vim" : "short";
}
