using Oomfi.Platform.Graph;
using Oomfi.Prefs;

using Vibekit.Nodes.Schema;

namespace Oomfi;

/// <summary>
/// File-drop classification actor.
///
/// Owns the modifier-capture frame loop and per-path routing policy that
/// decides whether a dropped file is a workflow JSON, a workflow-embedded
/// PNG, or a plain media image. Modifier keys (Shift/Ctrl/Alt) sampled
/// each frame let the user force a particular classification at drop time.
///
/// Collaborators are injected at construction so the router never reaches
/// through the app shell.
/// </summary>
public partial class OomfiApp
{
    private static readonly TraceLogger _logDnd = TraceLogger.Get(nameof(OomfiApp));

    private static readonly HashSet<string> _imageSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp"
    };

    // DnD collaborators reach through the partial-class members directly:
    //   notifier (AppKit), Prefs.Get<EditorPrefs>(), net.nodeCatalog,
    //   _nodeRenderer (image routing). Old wrapper-actor fields removed.
    //
    // Modifier keys sampled each frame so the drop callback (which fires
    // asynchronously) sees what was held.
    private HashSet<string> _dndMods = [];

    /// <summary>Sample modifier keys each frame for drop classification.</summary>
    public void CaptureModifiers()
    {
        ImGuiIOPtr      io   = ig.GetIO();
        HashSet<string> mods = new();
        if (io.KeyShift) mods.Add("shift");
        if (io.KeyCtrl) mods.Add("ctrl");
        if (io.KeyAlt) mods.Add("alt");
        _dndMods = mods;
    }

    /// <summary>Classify and dispatch a batch of dropped file paths.</summary>
    public void Route(IReadOnlyList<string> paths)
    {
        _log.TraceEvent("workflow.file_drop",
            $"count={paths.Count} mods=[{string.Join(",", _dndMods.OrderBy(s => s))}]");
        foreach (string pathStr in paths)
        {
            Classify(pathStr);
        }
    }

    /// <summary>Reset drop modifier state (called on app exit).</summary>
    public void ClearDnd()
    {
        _dndMods.Clear();
    }

    private bool ModifierActive(string name) => name != "none" && _dndMods.Contains(name);

    // EditorPrefs reach: typed prefs registry call replaces the python-style
    // `_editorPrefs` factory closure that lived on the old DnD actor.
    private bool PrefersNewTab() => ModifierActive(Prefs.Get<EditorPrefs>().DropNewTabModifier);
    private bool ForcesMedia() => ModifierActive(Prefs.Get<EditorPrefs>().DropForceMediaModifier);
    private bool ForcesWorkflow() => ModifierActive(Prefs.Get<EditorPrefs>().DropForceWorkflowModifier);

    /// <summary>Route a single dropped path to the appropriate handler.</summary>
    private void Classify(string path)
    {
        if (!File.Exists(path))
        {
            _log.TraceEvent("workflow.file_drop.missing", $"path={path}");
            notifier.Push($"Missing drop target: {Path.GetFileName(path)}", 3.0);
            return;
        }

        string suffix        = Path.GetExtension(path).ToLowerInvariant();
        bool   forceMedia    = ForcesMedia();
        bool   forceWorkflow = ForcesWorkflow();
        bool   forceNewTab   = PrefersNewTab();

        if (suffix == ".json")
        {
            _log.TraceEvent("workflow.file_drop.classified",
                $"path={path} kind=workflow_json new_tab={forceNewTab}");
            // Open() lives on the OomfiApp partial (Workspace.cs) — the
            // python WorkflowSessionOps was inlined into the app shell.
            Open(path);
            return;
        }

        if (_imageSuffixes.Contains(suffix))
        {
            WorkflowGraph? workflow = null;
            Dictionary<string, NodeDef>? fallbackTypes = null;
            if (suffix == ".png" && !forceMedia)
            {
                // TODO[integration]: load_workflow_from_png in oomfi.graph.workflow_io.
                workflow = WorkflowIO.LoadWorkflowFromPng(path, net.nodeCatalog, out Dictionary<string, NodeDef> loadedFallbackTypes);
                fallbackTypes = loadedFallbackTypes;
            }
            if (workflow is not null && forceWorkflow && !forceMedia)
            {
                _log.TraceEvent("workflow.file_drop.classified",
                    $"path={path} kind=workflow_png_forced new_tab={forceNewTab}");
                OpenFromPng(path, workflow, fallbackTypes);
                return;
            }
            if (workflow is not null && !forceMedia)
            {
                _log.TraceEvent("workflow.file_drop.classified",
                    $"path={path} kind=workflow_png new_tab={forceNewTab}");
                OpenFromPng(path, workflow, fallbackTypes);
                return;
            }
            _log.TraceEvent("workflow.file_drop.classified",
                $"path={path} kind=media_image new_tab={forceNewTab} " +
                $"force_media={forceMedia} force_workflow={forceWorkflow}");
            // Renderer owns NodeImageStore now; route the drop through its
            // typed renderer path. _nodeRenderer can still be null until a
            // NodesWindow exists, so the dropped image is silently ignored
            // pre-editor — workflow ingress (json/png) above is unaffected.
            _nodeRenderer?.Images.RouteImagePath(path, forceNewTab: forceNewTab);
            return;
        }

        _log.TraceEvent("workflow.file_drop.unsupported", $"suffix={suffix}");
        notifier.Push(
            $"Unsupported: {Path.GetExtension(path)} (need workflow json or image)",
            3.0);
    }
}
