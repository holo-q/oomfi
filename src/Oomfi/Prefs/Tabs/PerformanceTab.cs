using Vibekit.Core.Render;
using Vibekit.Platform.Windows;

namespace Oomfi;

/// <summary>
/// Performance preferences — FPS and rendering settings.
///
/// Needs both <see cref="PerformancePrefs"/> and <see cref="StartupPrefs"/>
/// sections — no app reference required. Port of Python
/// <c>oomfi.prefs.tabs.performance_tab.PerformanceTab</c>.
/// </summary>
public sealed class PerformanceTab : IPrefTab
{
    public string TabId    => "performance";
    public string TabIcon  => "gauge-high";
    public string TabLabel => "Performance";

    private readonly PerformancePrefs _performance;
    private readonly StartupPrefs     _startup;

    public PerformanceTab(PerformancePrefs performance, StartupPrefs startup)
    {
        _performance = performance;
        _startup     = startup;
    }

    // TODO[integration]: PrefTabGroup + PrefTabGroupKind already exist in
    // Vibekit.Platform.Preferences. The PrefGroups() shape below mirrors
    // Python's tuple-returning method.
    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new PrefTabGroup(PrefTabGroupKind.Standard, Gui),
    ];

    public void Gui()
    {
        var prefs    = _performance;
        var defaults = new PerformancePrefs();
        var startup  = _startup;

        // TODO[integration]: begin_table/setup_prefs_table/row_int/row_checkbox/
        // commit_pref_edit/section — all live in Vibekit.Platform.Preferences
        // pref_editor helpers. The shape below matches the Python source 1:1
        // so an editor wired to those helpers drops in cleanly.
        if (PrefEditor.BeginTable("performance", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Rendering");

            PrefEditor.CommitPrefEdit(
                PrefEditor.RowInt("Target FPS",
                    prefs.TargetFps, defaults.TargetFps, "perf_fps",
                    speed: 1, vmin: 15, vmax: 240, tip: "Frame rate limit"),
                prefs, nameof(prefs.TargetFps));
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowCheckbox("VSync",
                    prefs.VsyncEnabled, defaults.VsyncEnabled, "perf_vsync",
                    tip: "Vertical sync (reduces tearing)"),
                prefs, nameof(prefs.VsyncEnabled));

            PrefEditor.Section("Startup");
            PrefEditor.CommitPrefEdit(
                PrefEditor.RowCheckbox(
                    "Restore Tool Windows",
                    startup.RestoreToolWindowsOnLaunch, false,
                    "startup_restore_tool_windows",
                    tip: "Reopen utility windows like Preferences, Queue, Console, Model Browser, and trace tools on launch"),
                startup, nameof(startup.RestoreToolWindowsOnLaunch));

            PrefEditor.EndTable();
        }
    }
}
