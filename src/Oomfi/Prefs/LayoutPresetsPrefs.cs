namespace Oomfi;

/// <summary>
/// Persistence of named dockspace layout presets. Each preset captures
/// one saved ImGui-dockbuilder ini blob plus the per-workspace window
/// config overrides that belong to the layout (Gallery mode, Drawer
/// show_node_meta, History scope/presentation, …).
///
/// Port of Python <c>oomfi.prefs.layout_presets_prefs.LayoutPresetsPrefs</c>.
/// </summary>
public sealed class LayoutPresetsPrefs : Prefs
{
    public List<LayoutPreset> Items { get; set; } = [];
}

/// <summary>
/// One named layout preset. See <see cref="LayoutPresetsPrefs"/>.
/// </summary>
public sealed class LayoutPreset
{
    public string Name { get; set; }
    public string IniData { get; set; }
    public List<string> OpenWindows { get; set; }
    public Dictionary<string, Dictionary<string, object>> WindowConfig { get; set; }
    public bool IsBuiltin { get; set; }

    public LayoutPreset(
        string Name,
        string IniData,
        List<string> OpenWindows,
        Dictionary<string, Dictionary<string, object>> WindowConfig,
        bool IsBuiltin)
    {
        this.Name = Name;
        this.IniData = IniData;
        this.OpenWindows = OpenWindows;
        this.WindowConfig = WindowConfig;
        this.IsBuiltin = IsBuiltin;
    }
}

// ActiveLayoutPrefs is declared by Oomfi.Session's forward-declaration
// stub in WorkflowSessionPrefs.cs; we only need LayoutPresetsPrefs here.
//
// The Oomfi.Session file defines ActiveLayoutPrefs.Value as init-only — the
// layout migration code in OomfiApp.Layouts will need the integration pass
// to reconcile that to a mutable setter (Python's dataclass is mutable).
// TODO[integration]: change WorkflowSessionPrefs.cs's ActiveLayoutPrefs
// to have a regular setter when the sibling worker accepts the change.
