namespace Oomfi.Prefs.Tabs;

/// <summary>
/// Keybinds preferences tab (thin wrapper around vibekit's KeybindsGUI).
///
/// Already well-decoupled: extracts keybind_store, keyman, and reload
/// callback at construction time. The app reference was never stored.
///
/// TODO all of this should be on vibekit's side; no need for this ceremony.
/// Port of Python <c>oomfi.prefs.tabs.keybinds_tab.KeybindsTab</c>.
/// </summary>
public sealed class KeybindsTab : IPrefTab
{
    public string TabId => "keybinds";
    public string TabIcon => "keyboard";
    public string TabLabel => "Keybinds";

    // TODO[integration]: VibekitKeybindsGUI is the shared vibekit widget;
    // OmfiKeybindsGUI subclasses it to customize chord formatting so
    // compact aliases like "c-cr" stay readable in vim style while still
    // rendering as "Ctrl+Enter" in the human-friendly styles.
    readonly object _gui;

    public KeybindsTab(
        OmfiKeybindStore store,
        IKeybindManager keybindManager,
        Action onReload)
    {
        // TODO[integration]: build OmfiKeybindsGUI(store, keybindManager, onReload)
        _gui = new object();
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() => [
        new PrefTabGroup(PrefTabGroupKind.Standard, Gui),
    ];

    public void Gui()
    {
        // TODO[integration]: call _gui.Gui() once the vibekit KeybindsGUI
        // widget lands.
    }
}
