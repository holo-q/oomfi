using System.Reflection;

using Vibekit.Platform.Keybinds;

namespace Oomfi.Prefs;

/// <summary>
/// Bridges keybind defaults (from <c>omfi_keys.py</c> / <c>node_keys.py</c>)
/// with user overrides from <see cref="KeybindPrefs"/>. The keybind prefs
/// UI and <see cref="KeybindManager"/> both read the "effective" keys from
/// this store.
///
/// Port of Python <c>oomfi.prefs.omfi_keybind_store.OmfiKeybindStore</c>.
/// </summary>
public sealed class OmfiKeybindStore : IKeybindStore
{
    private static readonly TraceLogger log               = TraceLogger.Get("oomfi.keybinds");
    private static readonly char[]      chordListSeparators = ['\n'];
    private static readonly IReadOnlyDictionary<KeybindContext, Type> contexts =
        new Dictionary<KeybindContext, Type>
        {
            [KeybindContext.Main]   = typeof(OmfiKeys),
            [KeybindContext.AppKit] = typeof(AppKitKeys),
            [KeybindContext.Node]   = typeof(NodeKeys)
        };
    private static readonly IReadOnlyDictionary<KeybindContext, string> contextLabels =
        new Dictionary<KeybindContext, string>
        {
            [KeybindContext.Main]   = "Global",
            [KeybindContext.AppKit] = "Framework",
            [KeybindContext.Node]   = "Node Selection"
        };

    private readonly PrefsRegistry _prefs;
    // Main-context action registry — populated lazily from the generated
    // IActionProvider on first request. Used to live as a static scan
    // `typeof(OomfiApp).GetMethods(Public|Instance)` over MenuCommand attrs;
    // that reflection kill is now a compile-time emission in
    // Vibekit.Platform.Actions.Sourcegen.
    private readonly IActionProvider?                                                   _mainActionsProvider;
    private          IReadOnlyDictionary<KeybindContext, IReadOnlyDictionary<string, ActionSpec>>? _actionSpecs;

    public OmfiKeybindStore(PrefsRegistry prefs, IActionProvider? mainActions = null)
    {
        _prefs                = prefs;
        _mainActionsProvider  = mainActions;
    }

    public ChordDisplayStyle DisplayStyle
    {
        get => ParseDisplayStyle(KeyPrefs().DisplayStyle);
        set
        {
            KeybindPrefs kp   = KeyPrefs();
            string          prev = kp.DisplayStyle;
            string          next = SerializeDisplayStyle(value);
            if (prev == next) return;
            kp.DisplayStyle = next;
            Persist(kp);
            log.TraceTransition("keybind.display_style", prev, next);
        }
    }

    public IReadOnlyDictionary<string, string> GetContextLabels()
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach ((KeybindContext ctx, string label) in contextLabels)
            result[SerializeContext(ctx)] = label;
        return result;
    }

    public IReadOnlyDictionary<string, ActionSpec> GetActionSpecs(string context)
    {
        KeybindContext ctx = CoerceContext(context);
        return new Dictionary<string, ActionSpec>(ActionSpecs().GetValueOrDefault(ctx)
                                                  ?? new Dictionary<string, ActionSpec>(), StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, ChordBinding> GetDefaults(string context)
    {
        object target = CreateDefaults(CoerceContext(context));
        return BindingFields(target);
    }

    public IReadOnlyDictionary<string, ChordBinding?> GetOverrides()
    {
        Dictionary<string, ChordBinding?> result = new(StringComparer.Ordinal);
        foreach ((string key, string? value) in KeyPrefs().overrides)
            result[key] = DeserializeStoredBinding(value);
        return result;
    }

    public ChordBinding? GetDefaultChord(string context, string action)
    {
        IReadOnlyDictionary<string, ChordBinding> defaults = GetDefaults(context);
        return defaults.TryGetValue(action, out ChordBinding binding) ? binding : null;
    }

    public bool IsOverridden(string context, string action) =>
        KeyPrefs().overrides.ContainsKey(Qualify(context, action));

    public void SaveOverride(string context, string action, ChordBinding? chord)
    {
        string          qualified = Qualify(context, action);
        KeybindPrefs kp        = KeyPrefs();
        kp.overrides.TryGetValue(qualified, out string? prev);
        string? stored = chord is null ? null : SerializeStoredBinding(CanonicalizeBinding(chord.Value));
        kp.overrides[qualified] = stored;
        Persist(kp);
        if (prev != stored)
        {
            log.TraceTransition(
                "keybind.override",
                prev is null ? "(default)" : prev,
                stored is null ? "(default)" : stored);
        }
    }

    public void RemoveOverride(string context, string action)
    {
        string          qualified = Qualify(context, action);
        KeybindPrefs kp        = KeyPrefs();
        if (!kp.overrides.Remove(qualified, out string? prev)) return;
        Persist(kp);
        log.TraceTransition("keybind.override", prev ?? "(default)", "(default)");
    }

    public void ResetAll()
    {
        KeybindPrefs kp = KeyPrefs();
        if (kp.overrides.Count == 0) return;
        int prev = kp.overrides.Count;
        kp.overrides.Clear();
        Persist(kp);
        log.TraceTransition("keybind.overrides", $"{prev} overrides", "0 overrides");
    }

    /// <summary>
    /// Return the effective keys for a given context (defaults merged with
    /// user overrides). Port of Python <c>get_effective_keys</c>.
    /// </summary>
    public static object GetEffectiveKeys(KeybindContext context, PrefsRegistry prefs)
    {
        object                         target    = CreateDefaults(context);
        Dictionary<string, string?> overrides = prefs.Get<KeybindPrefs>().overrides;
        foreach (FieldInfo field in KeyFields(target.GetType()))
        {
            string qualified = $"{SerializeContext(context)}.{field.Name}";
            if (overrides.TryGetValue(qualified, out string? raw))
            {
                ChordBinding? binding = DeserializeStoredBinding(raw);
                field.SetValue(target, binding is null
                    ? string.Empty
                    : string.Join('\n', NormalizeBinding(binding.Value).Chords));
                continue;
            }

            if (field.GetValue(target) is string value && value.Length > 0)
                field.SetValue(target, NormalizeChord(value));
        }
        return target;
    }

    public static string FormatEffectiveKeybind(
        string context,
        string action,
        PrefsRegistry prefs,
        ChordDisplayStyle? style = null)
    {
        OmfiKeybindStore                           store     = new(prefs);
        IReadOnlyDictionary<string, ChordBinding?> overrides = store.GetOverrides();
        string                                        qualified = Qualify(context, action);
        ChordBinding? binding = overrides.TryGetValue(qualified, out ChordBinding? overrideBinding)
            ? overrideBinding
            : store.GetDefaultChord(context, action);
        return binding is null ? string.Empty : KeybindFormatting.FormatKeybindBinding(binding.Value, style ?? store.DisplayStyle);
    }

    private KeybindPrefs KeyPrefs() => _prefs.Get<KeybindPrefs>();

    private void Persist(KeybindPrefs keyPrefs) => _prefs.Save(keyPrefs);

    private IReadOnlyDictionary<KeybindContext, IReadOnlyDictionary<string, ActionSpec>> ActionSpecs()
    {
        if (_actionSpecs is not null) return _actionSpecs;
        _actionSpecs = new Dictionary<KeybindContext, IReadOnlyDictionary<string, ActionSpec>>
        {
            [KeybindContext.Main]   = MainActionSpecs(),
            [KeybindContext.AppKit] = AppKitActionSpecs(),
            [KeybindContext.Node]   = NodeActionSpecs()
        };
        return _actionSpecs;
    }

    /// <summary>
    /// Collect the main-context action specs by driving the generated
    /// <see cref="IActionProvider"/>. Falls back to an empty map when the
    /// construction seam didn't carry a provider — only the
    /// <see cref="FormatEffectiveKeybind"/> helper instantiates the store
    /// without an app reference, and that path never reads action specs.
    /// </summary>
    private IReadOnlyDictionary<string, ActionSpec> MainActionSpecs()
    {
        if (_mainActionsProvider is null)
            return new Dictionary<string, ActionSpec>(StringComparer.Ordinal);

        MainActionSink sink = new(SerializeContext(KeybindContext.Main));
        _mainActionsProvider.RegisterActions(sink);
        return sink.Specs;
    }

    /// <summary>
    /// Private <see cref="IActionRegistry"/> that folds generated
    /// <c>registry.Register(action,label,icon,path)</c> calls into a
    /// <c>context</c>-tagged <see cref="ActionSpec"/> map. Mirrors the
    /// record shape the old reflection scan used to build per method.
    /// </summary>
    private sealed class MainActionSink : IActionRegistry
    {
        private readonly string                             _context;
        private readonly Dictionary<string, ActionSpec>     _specs = new(StringComparer.Ordinal);

        public MainActionSink(string context)
        {
            _context = context;
        }

        public IReadOnlyDictionary<string, ActionSpec> Specs => _specs;

        public void Register(string action, string label, string icon, string path)
        {
            _specs[action] = new ActionSpec(action, label, icon, _context, path);
        }
    }

    private static IReadOnlyDictionary<string, ActionSpec> AppKitActionSpecs()
    {
        return new Dictionary<string, ActionSpec>(StringComparer.Ordinal)
        {
            ["hotReloadNotification"] = new("hotReloadNotification", "Hot Reload Notification", "bell", "appkit", "Dev/Hot Reload Notification"),
            ["openCommandPalette"]   = new("openCommandPalette", "Command Palette", "terminal", "appkit", "View/Command Palette"),
            ["copyWindowScreenshot"] = new("copyWindowScreenshot", "Copy Window Screenshot", "camera", "appkit", "Dev/Copy Window Screenshot"),
            ["togglePerfSample"]     = new("togglePerfSample", "Toggle Perf Sample", "gauge", "appkit", "Dev/Toggle Perf Sample"),
            ["toggleLogRecording"]   = new("toggleLogRecording", "Toggle Log Recording", "circle-dot", "appkit", "Dev/Toggle Log Recording"),
            ["copyRecentLogs"]       = new("copyRecentLogs", "Copy Recent Logs", "clipboard", "appkit", "Dev/Copy Recent Logs"),
            ["saveLayout"]           = new("saveLayout", "Save Layout", "floppy-disk", "appkit", "Layout/Save"),
            ["loadLayout"]           = new("loadLayout", "Load Layout", "folder-open", "appkit", "Layout/Load"),
            ["layoutPrev"]           = new("layoutPrev", "Previous Layout", "arrow-left", "appkit", "Layout/Previous"),
            ["layoutNext"]           = new("layoutNext", "Next Layout", "arrow-right", "appkit", "Layout/Next"),
            ["layout1"]              = new("layout1", "Layout 1", "1", "appkit", "Layout/1"),
            ["layout2"]              = new("layout2", "Layout 2", "2", "appkit", "Layout/2"),
            ["layout3"]              = new("layout3", "Layout 3", "3", "appkit", "Layout/3"),
            ["layout4"]              = new("layout4", "Layout 4", "4", "appkit", "Layout/4"),
            ["layout5"]              = new("layout5", "Layout 5", "5", "appkit", "Layout/5"),
            ["layout6"]              = new("layout6", "Layout 6", "6", "appkit", "Layout/6"),
            ["layout7"]              = new("layout7", "Layout 7", "7", "appkit", "Layout/7"),
            ["layout8"]              = new("layout8", "Layout 8", "8", "appkit", "Layout/8"),
            ["layout9"]              = new("layout9", "Layout 9", "9", "appkit", "Layout/9")
        };
    }

    private static IReadOnlyDictionary<string, ActionSpec> NodeActionSpecs()
    {
        return new Dictionary<string, ActionSpec>(StringComparer.Ordinal)
        {
            ["rename_node"]          = new("rename_node", "Rename Node", "pen", "node", "Node/Rename"),
            ["copy_nodes"]           = new("copy_nodes", "Copy Nodes", "copy", "node", "Node/Copy"),
            ["duplicate_nodes"]      = new("duplicate_nodes", "Duplicate Nodes", "clone", "node", "Node/Duplicate"),
            ["toggle_node_pin"]      = new("toggle_node_pin", "Toggle Pin", "thumbtack", "node", "Node/Pin"),
            ["toggle_node_collapse"] = new("toggle_node_collapse", "Toggle Collapse", "compress", "node", "Node/Collapse"),
            ["resize_nodes_to_fit"]  = new("resize_nodes_to_fit", "Resize to Fit", "arrows-to-circle", "node", "Node/Resize to Fit"),
            ["clone_nodes"]          = new("clone_nodes", "Clone Nodes", "clone", "node", "Node/Clone"),
            ["open_node_info"]       = new("open_node_info", "Node Info", "circle-info", "node", "Node/Info"),
            ["remove_nodes"]         = new("remove_nodes", "Remove Nodes", "trash", "node", "Node/Remove")
        };
    }

    private static object CreateDefaults(KeybindContext context) =>
        Activator.CreateInstance(contexts[context])
        ?? throw new InvalidOperationException($"No keybind defaults for {context}");

    private static Dictionary<string, ChordBinding> BindingFields(object target)
    {
        Dictionary<string, ChordBinding> result = new(StringComparer.Ordinal);
        foreach (FieldInfo field in KeyFields(target.GetType()))
        {
            if (field.GetValue(target) is not string value || value.Length == 0) continue;
            result[field.Name] = NormalizeBinding(ChordBinding.Single(value));
        }
        return result;
    }

    private static IReadOnlyList<FieldInfo> KeyFields(Type type) =>
        type.GetFields(BindingFlags.Instance | BindingFlags.Public);

    private static KeybindContext CoerceContext(string context)
    {
        string key = context.Trim().ToLowerInvariant();
        return key switch
        {
            "main"   => KeybindContext.Main,
            "appkit" => KeybindContext.AppKit,
            "node"   => KeybindContext.Node,
            var _    => throw new ArgumentException($"Unknown keybind context: {context}", nameof(context))
        };
    }

    private static string SerializeContext(KeybindContext context) => context switch
    {
        KeybindContext.Main   => "main",
        KeybindContext.AppKit => "appkit",
        KeybindContext.Node   => "node",
        var _                 => throw new ArgumentOutOfRangeException(nameof(context), context, null)
    };

    private static string Qualify(string context, string action) => $"{SerializeContext(CoerceContext(context))}.{action}";

    private static ChordBinding CanonicalizeBinding(ChordBinding binding) =>
        ChordBinding.Many(Dedupe(binding.Chords.Select(CanonicalizeChord)));

    private static ChordBinding NormalizeBinding(ChordBinding binding) =>
        ChordBinding.Many(Dedupe(binding.Chords.Select(NormalizeChord)));

    private static string CanonicalizeChord(string chord) => RewriteKeyToken(chord, new Dictionary<string, string>
    {
        ["enter"]  = "cr",
        ["return"] = "cr"
    });

    private static string NormalizeChord(string chord) => RewriteKeyToken(chord, new Dictionary<string, string>
    {
        ["cr"]     = "enter",
        ["return"] = "enter"
    });

    private static string RewriteKeyToken(string chordString, IReadOnlyDictionary<string, string> aliases)
    {
        string[] parts = chordString.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return chordString;
        string last                                                  = parts[^1].ToLowerInvariant();
        if (aliases.TryGetValue(last, out string? mapped)) parts[^1] = mapped;
        return string.Join('-', parts);
    }

    private static List<string> Dedupe(IEnumerable<string> chords)
    {
        List<string>    result = new();
        HashSet<string> seen   = new(StringComparer.Ordinal);
        foreach (string chord in chords)
        {
            if (string.IsNullOrEmpty(chord) || !seen.Add(chord)) continue;
            result.Add(chord);
        }
        return result;
    }

    private static ChordBinding? DeserializeStoredBinding(string? raw)
    {
        if (raw is null) return null;
        string[] chords = raw.Split(chordListSeparators, StringSplitOptions.RemoveEmptyEntries);
        return chords.Length == 0 ? null : ChordBinding.Many(chords);
    }

    private static string? SerializeStoredBinding(ChordBinding? binding)
    {
        if (binding is null) return null;
        return string.Join('\n', binding.Value.Chords);
    }

    private static ChordDisplayStyle ParseDisplayStyle(string value) => value.ToLowerInvariant() switch
    {
        "vim"   => ChordDisplayStyle.Vim,
        "lower" => ChordDisplayStyle.Lower,
        "short" => ChordDisplayStyle.Short,
        "long"  => ChordDisplayStyle.Long,
        "human" => ChordDisplayStyle.Long,
        var _   => ChordDisplayStyle.Short
    };

    private static string SerializeDisplayStyle(ChordDisplayStyle style) => style switch
    {
        ChordDisplayStyle.Vim   => "vim",
        ChordDisplayStyle.Lower => "lower",
        ChordDisplayStyle.Short => "short",
        ChordDisplayStyle.Long  => "long",
        var _                   => "short"
    };

}

/// <summary>
/// Context groups that keybinds belong to. Port of Python
/// <c>oomfi.prefs.keybind_context.KeybindContext</c>.
/// </summary>
public enum KeybindContext
{
    Main,
    AppKit,
    Node
}

/// <summary>
/// Format a keybind binding tuple for display. Kept as a helper so other
/// modules can format the same way.
/// </summary>
public static class KeybindFormatting
{
    public static string FormatKeybindBinding(ChordBinding binding, ChordDisplayStyle displayStyle)
    {
        List<string> formatted = new(binding.Chords.Count);
        foreach (string chord in binding.Chords)
        {
            string canonical = chord.Replace("-enter", "-cr", StringComparison.Ordinal);
            if (displayStyle == ChordDisplayStyle.Vim)
            {
                formatted.Add(canonical);
                continue;
            }
            string normalized = canonical.Replace("-cr", "-enter", StringComparison.Ordinal);
            formatted.Add(Vibekit.Platform.Keybinds.KeybindManager.FormatChordString(normalized, displayStyle));
        }
        return string.Join(" / ", formatted);
    }
}

internal sealed class OmfiKeys
{
    public string newWorkflow     = "";
    public string openFile        = "c-o";
    public string saveFile        = "c-s";
    public string saveAs          = "c-s-s";
    public string connectServer   = "c-s-c";
    public string queuePrompt     = "c-cr";
    public string openPreferences = "c-a-s";
    public string copyNodeInfo    = "c-c";
    public string undo            = "c-z";
    public string redo            = "c-s-z";
}

internal sealed class NodeKeys
{
    public string renameNode         = "";
    public string copyNodes          = "";
    public string duplicateNodes     = "";
    public string toggleNodePin      = "";
    public string toggleNodeCollapse = "";
    public string resizeNodesToFit   = "";
    public string cloneNodes         = "";
    public string openNodeInfo       = "";
    public string removeNodes        = "";
}
