using Vibekit.Platform.Chrome;
using PlatformKeybindManager = Vibekit.Platform.Keybinds.KeybindManager;

namespace Oomfi;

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
    public string TabId    => "keybinds";
    public string TabIcon  => "keyboard";
    public string TabLabel => "Keybinds";

    private readonly KeybindsGuiWidget _gui;

    public KeybindsTab(
        OmfiKeybindStore store,
        KeybindManager keybindManager,
        Action onReload)
    {
        _gui = new KeybindsGuiWidget(store, ResolvePlatformKeybindManager(keybindManager), onReload);
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new PrefTabGroup(PrefTabGroupKind.Standard, Gui),
    ];

    public void Gui()
    {
        _gui.Gui();
    }

    private static PlatformKeybindManager ResolvePlatformKeybindManager(KeybindManager keybindManager)
    {
        return keybindManager as object is PlatformKeybindManager platform
            ? platform
            : new PlatformKeybindManager();
    }
}
