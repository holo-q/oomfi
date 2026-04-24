// Workspace authority + workflow file I/O state.
//
// AppWorkspace is the live tab/workflow authority; WorkflowSessionOps handles
// file dialogs, save/open, startup load; WorkflowOutputHistory is the
// per-workflow output surface that Media/Net reach into.
//
// Shell-facing workflow properties (Workflow / ActiveWorkflowId) live here
// because callers (menus, keybinds, gallery) ask at the app level — the
// actor-level API is narrower.
namespace Oomfi;

public partial class OomfiApp {
    private WorkflowOutputHistory _outputHistory;
    private AppWorkspace          _workspace;
    private WorkflowSessionOps    _fileOps;

    public AppWorkspace Workspace =>
        _workspace ?? throw new InvalidOperationException("OomfiApp.Workspace accessed before OnSetup.");

    /// <summary>
    /// Narrow collaborator surface mirroring Python ``OmfiApp.output_history`` —
    /// HistoryWindow / BenchWindow read this directly instead of reflecting into
    /// ``_outputHistory``. Exposed here alongside ``Workspace`` / ``Workflow``
    /// because output history is a workspace-scope actor in the refactor.
    /// </summary>
    public WorkflowOutputHistory OutputHistory => _outputHistory;

    /// <summary>
    /// Port of Python ``OmfiApp.workflow`` property. Active workflow;
    /// kept on the app as a stable shell-facing property.
    /// </summary>
    public WorkflowGraph? Workflow {
        get => _workspace?.Workflow;
        set {
            if (_workspace is not null) _workspace.Workflow = value;
        }
    }

    public string? ActiveWorkflowId => _workspace?.ActiveId;

    /// <summary>
    /// Route gallery drag payload to file_ops for workflow-from-PNG opening.
    /// Python: ``OmfiApp.on_gallery_drop``.
    /// </summary>
    public void OnGalleryDrop(int dragId) {
        _fileOps.OpenGalleryDrop(dragId, _windowset.ResolveGalleryDragPath);
    }

    /// <summary>Reset pending dialog and drop modifier state on exit.</summary>
    private void ClearWorkflowFileState() {
        _fileOps?.ClearState();
        _dnd?.ClearState();
    }
}
