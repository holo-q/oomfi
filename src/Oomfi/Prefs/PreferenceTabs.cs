using Vibekit.Core.Chrome;
using Vibekit.Core.Render;
using Vibekit.Platform.Windows;

namespace Oomfi;

/// <summary>
/// Oomfi preferences definitions — tabs and reset behavior only.
///
/// The reusable window chrome lives in vibekit. oomfi should only
/// describe its app-specific settings surface: which tabs exist and what
/// "Reset All" means for this app.
///
/// Port of Python <c>oomfi.prefs.__init__</c>.
/// </summary>
public static class PreferenceTabs
{
    /// <summary>
    /// Return oomfi's app-specific preference tabs for the generic window.
    ///
    /// Each tab receives only its specific dependencies — never the full
    /// app. This follows the Actor Law: inject collaborators, not the
    /// world.
    ///
    /// <para>The <paramref name="app"/> argument is typed as <c>object</c>
    /// because Oomfi.Prefs cannot reference Oomfi (circular). In
    /// Python this is duck-typed; the build_preferences_tabs call below
    /// only ever reads the <c>Prefs</c>/<c>Theme</c>/<c>Notifier</c>/
    /// <c>KeyBindStore</c>/<c>Keyman</c>/<c>ReloadKeybinds</c> surface.
    /// The extension method <see cref="BuildPreferencesTabs"/> wraps this
    /// so the actual call site in <c>OomfiApp</c> stays typed.</para>
    /// </summary>
    public static IReadOnlyList<IPrefTab> Build(OomfiApp host) =>
    [
        new AppearanceTab(
            theme: host.Prefs.Get<OmfiThemePrefs>(),
            onThemeChanged: host.Theme.ApplyAndSave,
            notify: msg => host.Notifier.Push(msg, 2.0)),
        new EditorTab(editor: host.Prefs.Get<EditorPrefs>()),
        new ServerTab(server: host.Prefs.Get<ServerConfig>()),
        new PerformanceTab(
            performance: host.Prefs.Get<PerformancePrefs>(),
            startup: host.Prefs.Get<StartupPrefs>()),
        new KeybindsTab(
            store: host.KeybindStore,
            keybindManager: host.Keybinds,
            onReload: host.ReloadKeybinds),
    ];

    /// <summary>
    /// Reset oomfi prefs to factory defaults and reapply runtime side
    /// effects. Port of Python <c>reset_all_preferences</c>.
    /// </summary>
    public static void ResetAll(OomfiApp host)
    {
        host.Prefs.Save(new ServerConfig());
        host.Prefs.Save(new EditorPrefs());
        host.Prefs.Save(new PerformancePrefs());
        host.Prefs.Save(new StartupPrefs());
        host.Prefs.Save(new GalleryPrefs());
        host.Prefs.Save(new KeybindPrefs());
        host.Prefs.Save(OmfiThemePrefs.CreateDefault());
        host.ReloadKeybinds();
        host.Theme.ApplyAndSave();
    }
}
