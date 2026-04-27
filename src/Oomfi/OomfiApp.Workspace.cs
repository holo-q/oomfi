// Workspace authority + workflow file I/O state.
//
// OomfiWorkspace is the live tab/workflow authority; WorkflowSessionOps handles
// file dialogs, save/open, and startup load. Output/run state lives directly on
// each WorkflowTab and is indexed by OomfiWorkspace for cross-tab lookup.
//
// Shell-facing workflow properties (Workflow / ActiveWorkflow) live here
// because callers (menus, keybinds, gallery) ask at the app level — the
// actor-level API is narrower.

using Oomfi.Platform.Graph;
using Oomfi.Windows.Gallery;

using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Schema;

namespace Oomfi;

public partial class OomfiApp
{
    // /// <summary>
    // /// Port of Python ``OmfiApp.workflow`` property. Active workflow;
    // /// kept on the app as a stable shell-facing property.
    // /// </summary>
    // public WorkflowGraph? Workflow
    // {
    //     get => workspace?.Workflow;
    //     set
    //     {
    //         if (workspace is not null) workspace.Workflow = value;
    //     }
    // }

    // public WorkflowId? ActiveWorkflow => WorkflowId.FromNullable(workspace?.ActiveId);

    private string? _startupLoadPath;
    private string? _pendingOpenPath;

    private readonly Action<Action<string>>? _openFileDialog;

    // public IReadOnlyDictionary<string, EditorSessionState> SnapshotEditorTabs()
    // {
    //     if (editor is null) return new Dictionary<string, EditorSessionState>();
    //     return editor.CaptureTabStates();
    // }

    public NodeKey? GetSelectedEditorNode()
    {
        NodeEditorWidget? widget = editor?.ActiveWidget;
        if (widget is null || widget.SelectedNodes.Count == 0) return null;
        return widget.SelectedNodes[0];
    }

    public string? ResolveGalleryDragPath(int dragId)
    {
        if (gallery is null) return null;
        GalleryEntry? entry = gallery.ResolveDrag(dragId);
        return entry?.Path;
    }

    public void SetExecutingNodes(HashSet<NodeKey> nodes)
    {
        NodeEditorWidget? widget = editor?.ActiveWidget;
        if (widget is null) return;

        widget.ExecutingNodes = nodes;
    }

    // ════════════════════════════════════════════════════════════════════
    // Startup load
    // ════════════════════════════════════════════════════════════════════

    /// <summary>True when a CLI <c>--load</c> path is still pending consumption.</summary>
    public bool HasStartupLoad => _startupLoadPath is not null;

    public string? ConsumeStartupLoadPath()
    {
        string? path = _startupLoadPath;
        _startupLoadPath = null;
        return path;
    }

    public void AutoLoadStartupFile()
    {
        string? path = ConsumeStartupLoadPath();
        if (path is null) return;

        using IDisposable span   = _log.TraceSpan("workflow.startup_load");
        string            suffix = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            switch (suffix)
            {
                case ".png":
                    OpenFromPng(path);
                    break;
                case ".json":
                    Open(path);
                    break;
                default:
                    _log.TraceWarn("workflow.startup_load.unsupported", suffix);
                    notifier?.Push($"Unsupported: {suffix}", 3.0);
                    break;
            }
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.startup_load.failed", exc.GetType().Name);
            notifier?.Push($"Load failed: {exc.Message}", 5.0);
        }
    }

    public void OpenPicker()
    {
        void AcceptOpenPath(string path)
        {
            _pendingOpenPath = path;
            _log.TraceEvent("workflow.dialog.selected", $"open path={path}");
        }

        _log.TraceEvent("workflow.dialog.requested", "open");
        if (_openFileDialog is null)
        {
            _log.TraceWarn("workflow.dialog.not_connected", "open");
            notifier?.Push("Open dialog is not connected", 3.0);
            return;
        }
        try
        {
            _openFileDialog(AcceptOpenPath);
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.dialog.open.failed", exc.GetType().Name);
            notifier?.Push($"Open dialog failed: {exc.Message}", 5.0);
        }
    }

    /// <summary>
    /// Route gallery drag payload to file_ops for workflow-from-PNG opening.
    /// Python: ``OmfiApp.on_gallery_drop``.
    /// </summary>
    public void OnGalleryDrop(int dragId)
    {
        OpenGalleryDrop(dragId, ResolveGalleryDragPath);
    }

    private void DrainFileDialogs()
    {
        if (_pendingOpenPath is not null)
        {
            string? path = _pendingOpenPath;
            _pendingOpenPath = null;
            _log.TraceEvent("workflow.dialog.accepted", $"open path={path}");
            Open(path);
        }
    }

    /// <summary>Reset pending dialog and drop modifier state on exit.</summary>
    private void ClearWorkflowFileState()
    {
        ClearDnd();
    }

    /// <summary>Open a JSON workflow file into this workspace tab.</summary>
    public bool Open(string path)
    {
        try
        {
            WorkflowGraph graph = WorkflowIO.LoadWorkflow(path, net.nodeCatalog, out Dictionary<string, NodeDef> fallbackTypes);
            string        stem  = Path.GetFileNameWithoutExtension(path);
            WorkflowTab tab = new(graph)
            {
                Name         = stem,
                SavePath     = path,
                notifier     = notifier,
                saveWorkflow = workspace.SaveWorkflow
            };
            tab.ReplaceFallbackTypes(fallbackTypes);
            workspace.AddTab(tab);
            workspace.Activate(tab.ID);
            _log.TraceEvent("workflow.open.loaded", $"path={path} id={tab.ID}");
            notifier?.Push($"Opened: {path}", 3.0);
            return true;
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.open.failed", exc.GetType().Name);
            notifier?.Push($"Open failed: {exc.Message}", 5.0);
            return false;
        }
    }

    /// <summary>Load a workflow embedded in a PNG image, or open a pre-parsed one.</summary>
    public bool OpenFromPng(
        string path,
        WorkflowGraph? workflow = null,
        IReadOnlyDictionary<string, NodeDef>? fallbackTypes = null)
    {
        using IDisposable span = _log.TraceSpan("workflow.open_png");
        try
        {
            IReadOnlyDictionary<string, NodeDef> tabFallbackTypes;
            WorkflowGraph? wf = workflow;
            if (wf is null)
            {
                wf = WorkflowIO.LoadWorkflowFromPng(path, net.nodeCatalog, out Dictionary<string, NodeDef> loadedFallbackTypes);
                tabFallbackTypes = loadedFallbackTypes;
            }
            else
            {
                tabFallbackTypes = fallbackTypes ?? new Dictionary<string, NodeDef>(StringComparer.Ordinal);
            }
            if (wf is null)
            {
                _log.TraceEvent("workflow.open_png.missing", path);
                notifier?.Push("No workflow found in image", 3.0);
                return false;
            }
            string stem = Path.GetFileNameWithoutExtension(path);
            WorkflowTab tab = new(wf)
            {
                Name         = stem,
                notifier     = notifier,
                saveWorkflow = workspace.SaveWorkflow
            };
            tab.ReplaceFallbackTypes(tabFallbackTypes);
            workspace.AddTab(tab);
            workspace.Activate(tab.ID);
            _log.TraceEvent("workflow.open_png.loaded", $"path={path} id={tab.ID}");
            notifier?.Push($"Loaded workflow from {Path.GetFileName(path)}", 3.0);
            return true;
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.open_png.failed", exc.GetType().Name);
            notifier?.Push($"Load failed: {exc.Message}", 5.0);
            return false;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Gallery drop — open workflow from gallery drag payload
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Handle a gallery drag payload by resolving the path and opening it.</summary>
    public void OpenGalleryDrop(int dragId, Func<int, string?> resolvePath)
    {
        string? path = resolvePath(dragId);
        _log.TraceEvent("workflow.gallery_drop", $"drag_id={dragId} path={path}");
        if (path is not null)
            OpenFromPng(path);
    }
}
