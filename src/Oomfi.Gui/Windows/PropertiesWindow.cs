namespace Oomfi.Gui.Windows;

/// <summary>
/// Properties window — full parameter editor for the selected node.
///
/// Provides larger, more detailed editing widgets than the inline node widgets:
///   - Multi-line text areas for prompt strings (vs single-line inline)
///   - Seed field with randomize button
///   - Full slider ranges with numeric input
///   - Combo boxes at full width
///   - Node type info and description header
///
/// Reads selected_nodes from the NodeEditorWidget each frame. When multiple
/// nodes are selected, shows properties for the first one. Parameters are
/// filtered to exclude connection-only types (IMAGE, MODEL, etc.) that have
/// no sensible inline editor — those are wired via edges in the graph.
///
/// TODO move to vibekit and make into a proper Unity3D style inspector for an
/// app-wide selection model.
///
/// Composes a <see cref="Widgets.Nodes.ParamSurface"/> for the actual widget
/// rendering — the surface owns multiline editor state and the typed widget
/// dispatch vocabulary.
/// </summary>
public sealed class PropertiesWindow : BaseWindow
{
    private readonly Widgets.Nodes.ParamSurface _params;

    public PropertiesWindow(object app) : base(app, "Properties")
    {
        _params = new Widgets.Nodes.ParamSurface("Properties",
            workflowScopeFn: () => null /* TODO[integration]: OomfiApp.ActiveWorkflowId */);
    }

    public override void GuiInside()
    {
        _params.BeginFrame();
        try
        {
            // TODO[integration]: read editor_wnd.active_widget.selected_nodes, workflow,
            //                    pins from WorkflowGraph (W13), render header + params.
            ImGui.TextDisabled("Select a node to edit properties");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    /// <summary>Render a single parameter: label + full-width widget.</summary>
    private void GuiParam(object workflow, string nodeId, object pin, Dictionary<string, object?> parameters)
    {
        // TODO[integration]: push_id, gui_param_label, gui_browse_button, gui_param_control
    }

    private void GuiBrowseButton(object pin)
    {
        // TODO[integration]: ModelBrowser window lookup via OomfiApp.WindowSet
    }
}
