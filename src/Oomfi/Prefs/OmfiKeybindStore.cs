namespace Oomfi;

/// <summary>
/// Bridges keybind defaults (from <c>omfi_keys.py</c> / <c>node_keys.py</c>)
/// with user overrides from <see cref="KeybindPrefs"/>. The keybind prefs
/// UI and <see cref="KeybindManager"/> both read the "effective" keys from
/// this store.
///
/// Port of Python <c>oomfi.prefs.omfi_keybind_store.OmfiKeybindStore</c>.
/// Much of the real surface (default chord tables, contexts, display-style
/// formatters) is shared with vibekit; this shell captures the constructor
/// + namespace shape so other code can reference the type.
/// </summary>
public sealed class OmfiKeybindStore
{
    private readonly PrefsRegistry _prefs;

    public string DisplayStyle { get; set; } = "human";

    public OmfiKeybindStore(PrefsRegistry prefs)
    {
        _prefs = prefs;
    }

    public IReadOnlyDictionary<string, object?> GetOverrides()
    {
        // TODO[integration]: real shape reads from KeybindPrefs.overrides.
        return new Dictionary<string, object?>();
    }

    public object? GetDefaultChord(string context, string action)
    {
        // TODO[integration]: pull from omfi_keys / node_keys default tables.
        return null;
    }

    /// <summary>
    /// Return the effective keys for a given context (defaults merged with
    /// user overrides). Port of Python <c>get_effective_keys</c>.
    /// </summary>
    public static object GetEffectiveKeys(KeybindContext context, PrefsRegistry prefs)
    {
        // TODO[integration]: real implementation delegates to the vibekit
        // KeybindStore merge logic.
        return new object();
    }
}

/// <summary>
/// Context groups that keybinds belong to. Port of Python
/// <c>oomfi.prefs.keybind_context.KeybindContext</c>.
/// </summary>
public enum KeybindContext
{
    Main,
    AppKit,
}

/// <summary>
/// Format a keybind binding tuple for display. Kept as a helper so other
/// modules can format the same way.
/// </summary>
public static class KeybindFormatting
{
    public static string FormatKeybindBinding(object binding, string displayStyle)
    {
        // TODO[integration]: shared with vibekit keybinds widget.
        return binding.ToString() ?? "";
    }
}
