using ImGuiNET;
using Vibekit.Core.Chrome;
using Vibekit.Tracing;

// Port of oomfi/app_dnd_handlers.py — DropRouter / file-drop classification.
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
public sealed class AppDndHandlers
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.app_dnd");

    private static readonly HashSet<string> _imageSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp",
    };

    private readonly WorkflowSessionOps _fileOps;
    private readonly NodeImageStore     _nodeImages;
    private readonly Notifier           _notifier;
    private readonly Func<EditorPrefs>  _editorPrefs;
    private readonly NodeRegistry       _registry;
    // Modifier keys sampled each frame so the drop callback (which fires
    // asynchronously) sees what was held.
    private HashSet<string> _mods = [];

    public AppDndHandlers(
        WorkflowSessionOps fileOps,
        NodeImageStore nodeImages,
        Notifier notifier,
        Func<EditorPrefs> editorPrefs,
        NodeRegistry registry)
    {
        _fileOps     = fileOps;
        _nodeImages  = nodeImages;
        _notifier    = notifier;
        _editorPrefs = editorPrefs;
        _registry    = registry;
    }

    /// <summary>Sample modifier keys each frame for drop classification.</summary>
    public void CaptureModifiers()
    {
        var io   = ImGui.GetIO();
        var mods = new HashSet<string>();
        if (io.KeyShift) mods.Add("shift");
        if (io.KeyCtrl) mods.Add("ctrl");
        if (io.KeyAlt) mods.Add("alt");
        _mods = mods;
    }

    /// <summary>Classify and dispatch a batch of dropped file paths.</summary>
    public void Route(IReadOnlyList<string> paths)
    {
        _trace.TraceEvent("workflow.file_drop",
            $"count={paths.Count} mods=[{string.Join(",", _mods.OrderBy(s => s))}]");
        foreach (var pathStr in paths)
        {
            Classify(pathStr);
        }
    }

    /// <summary>Reset drop modifier state (called on app exit).</summary>
    public void ClearState() => _mods.Clear();

    private bool ModifierActive(string name) => name != "none" && _mods.Contains(name);

    private bool PrefersNewTab() => ModifierActive(_editorPrefs().DropNewTabModifier);
    private bool ForcesMedia() => ModifierActive(_editorPrefs().DropForceMediaModifier);
    private bool ForcesWorkflow() => ModifierActive(_editorPrefs().DropForceWorkflowModifier);

    /// <summary>Route a single dropped path to the appropriate handler.</summary>
    private void Classify(string path)
    {
        if (!File.Exists(path))
        {
            _trace.TraceEvent("workflow.file_drop.missing", $"path={path}");
            _notifier.Push($"Missing drop target: {Path.GetFileName(path)}", 3.0);
            return;
        }

        var suffix        = Path.GetExtension(path).ToLowerInvariant();
        var forceMedia    = ForcesMedia();
        var forceWorkflow = ForcesWorkflow();
        var forceNewTab   = PrefersNewTab();

        if (suffix == ".json")
        {
            _trace.TraceEvent("workflow.file_drop.classified",
                $"path={path} kind=workflow_json new_tab={forceNewTab}");
            _fileOps.Open(path);
            return;
        }

        if (_imageSuffixes.Contains(suffix))
        {
            WorkflowGraph? workflow = null;
            if (suffix == ".png" && !forceMedia)
            {
                // TODO[integration]: load_workflow_from_png in oomfi.graph.workflow_io.
                workflow = WorkflowIo.LoadWorkflowFromPng(path, _registry);
            }
            if (workflow is not null && forceWorkflow && !forceMedia)
            {
                _trace.TraceEvent("workflow.file_drop.classified",
                    $"path={path} kind=workflow_png_forced new_tab={forceNewTab}");
                _fileOps.OpenFromPng(path, workflow: workflow);
                return;
            }
            if (workflow is not null && !forceMedia)
            {
                _trace.TraceEvent("workflow.file_drop.classified",
                    $"path={path} kind=workflow_png new_tab={forceNewTab}");
                _fileOps.OpenFromPng(path, workflow: workflow);
                return;
            }
            _trace.TraceEvent("workflow.file_drop.classified",
                $"path={path} kind=media_image new_tab={forceNewTab} " +
                $"force_media={forceMedia} force_workflow={forceWorkflow}");
            _nodeImages.RouteImagePath(path, forceNewTab: forceNewTab);
            return;
        }

        _trace.TraceEvent("workflow.file_drop.unsupported", $"suffix={suffix}");
        _notifier.Push(
            $"Unsupported: {Path.GetExtension(path)} (need workflow json or image)",
            3.0);
    }
}
