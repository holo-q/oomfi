namespace Oomfi.Gui.Windows;

/// <summary>
/// Drawer window — linear workflow controls in derived execution order.
///
/// This is oomfi's non-graph presentation of a workflow. v1 keeps the
/// ordering derived and deterministic instead of user-reorderable so Bench
/// can land on a coherent substrate before introducing more opinionated
/// control surfaces.
///
/// Composes a <see cref="Widgets.Nodes.ParamSurface"/> for parameter widget
/// rendering — no longer inherits from PropertiesWindow. Each surface
/// maintains independent multiline editor state (cursor, selection, undo)
/// while sharing the same ComfyUI widget vocabulary.
/// </summary>
public sealed class DrawerWindow : BaseWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.drawer");

    private readonly Widgets.Nodes.ParamSurface _params;
    private string? _lastWorkflowTrace;
    private bool? _lastShowMetaTrace;

    public DrawerWindow(object app) : base(app, "Drawer")
    {
        _params = new Widgets.Nodes.ParamSurface("Drawer",
            // TODO[integration]: workflow_scope_fn closure over OomfiApp.ActiveWorkflowId
            workflowScopeFn: () => null);
    }

    public override void GuiInside()
    {
        _params.BeginFrame();
        try
        {
            // TODO[integration]: pull workflow from OomfiApp; iterate execution_order_node_ids.
            ImGui.TextDisabled("No workflow loaded");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    /// <summary>
    /// Render one workflow node as a padded card in Drawer.
    ///
    /// Bench's linear mode should read like a deliberate alternate UX surface,
    /// not a raw inspector dump. Cards give each execution step a distinct
    /// container and background while keeping the existing property widgets.
    /// The per-node table makes Drawer read like a linear control sheet:
    /// labels stay on the same row as their controls, and the control column
    /// lines up across the whole node instead of drifting per widget type.
    /// </summary>
    private void GuiNodeCard(object workflow, string nodeId, string nodeTypeId,
                             string title, IReadOnlyList<object> inputs,
                             Dictionary<string, object?> parameters)
    {
        // TODO[integration]: begin_child_card / ParamSurface widgets
    }
}

/// <summary>Per-window layout config stored under the window's layout slot.</summary>
public sealed record DrawerWindowConfig(bool ShowNodeMeta = false);
