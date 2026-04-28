using Oomfi.Platform.Graph;
using Oomfi.Platform.Ids;
using Oomfi.Platform.Render;

using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;
using Vibekit.Platform;

namespace Oomfi.Windows;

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
/// Reads selected_nodes from the active NodeEditorWidget each frame. When
/// multiple nodes are selected, shows properties for the first one. Parameters
/// are filtered to exclude connection-only types (IMAGE, MODEL, etc.) that
/// have no sensible inline editor — those are wired via edges in the graph.
///
/// Future extraction target: move to vibekit as a proper inspector for an
/// app-wide selection model once selection is no longer node-editor local.
///
/// Composes a <see cref="ComfyParamRenderer"/> for the actual widget
/// rendering — the renderer owns multiline editor state and the typed widget
/// dispatch vocabulary.
///
/// Dependencies are injected explicitly: the active editor widget (selection
/// source), the active workflow graph + workflow id, the node-def resolver,
/// and the model-browser window. The window only reaches AppKit through
/// <see cref="BaseWindow.App"/> for generic <c>OpenWindow</c> dispatch.
/// </summary>
public sealed class PropertiesWindow : BaseWindow
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.properties");

    private readonly ComfyParamRenderer                      _params;
    private readonly Func<NodeEditorWidget?>                 _activeEditorWidget;
    private readonly Func<WorkflowGraph?>                    _activeWorkflow;
    private readonly Func<WorkflowGraph, NodeTypeKey, NodeDef?> _resolveNodeDef;
    private readonly ModelBrowserWindow                      _modelBrowser;

    public override string  Title      => "Properties";
    public override string? Icon       => null;
    public override string  StorageKey => "Properties";

    public PropertiesWindow(
        AppKit                                       app,
        Func<NodeEditorWidget?>                      activeEditorWidget,
        Func<WorkflowGraph?>                         activeWorkflow,
        Func<WorkflowId?>                            activeWorkflowId,
        Func<WorkflowGraph, NodeTypeKey, NodeDef?>   resolveNodeDef,
        ModelBrowserWindow                           modelBrowser)
        : base(app)
    {
        _activeEditorWidget = activeEditorWidget;
        _activeWorkflow     = activeWorkflow;
        _resolveNodeDef     = resolveNodeDef;
        _modelBrowser       = modelBrowser;
        _params             = new ComfyParamRenderer("Properties", activeWorkflowId);
    }

    public override void GUI_Inside()
    {
        _params.BeginFrame();
        try
        {
            NodeEditorWidget? widget = _activeEditorWidget();
            if (widget is null)
            {
                ig.TextDisabled("No editor active");
                return;
            }

            WorkflowGraph? workflow = _activeWorkflow();
            if (workflow is null)
            {
                ig.TextDisabled("No workflow loaded");
                return;
            }

            List<NodeKey> selectedNodes = widget.SelectedNodes;
            if (selectedNodes.Count == 0)
            {
                ig.TextDisabled("Select a node to edit properties");
                return;
            }

            NodeKey key = selectedNodes[0];
            GraphNode? node = workflow.GetNode(key);
            if (node is null)
            {
                ig.TextDisabled($"Node {key} not found");
                log.TraceWarn("properties.node_missing", $"node={key}");
                return;
            }

            NodeDef? typeDef = _resolveNodeDef(workflow, node.typeId);
            string label = typeDef is null || string.IsNullOrEmpty(typeDef.Label)
                ? node.typeId
                : typeDef.Label;

            ig.TextUnformatted(label);
            ig.TextDisabled($"ID: {key}  Type: {node.typeId}");
            if (typeDef is not null && !string.IsNullOrWhiteSpace(typeDef.Description))
            {
                string description = typeDef.Description
                    .Replace("[missing-node] ", "", StringComparison.Ordinal)
                    .Trim();
                if (description.Length > 0)
                    ig.TextWrapped(description);
            }
            ig.Separator();

            if (typeDef is null)
            {
                ig.TextDisabled("No type definition available");
                return;
            }

            int          rendered = 0;
            List<PinDef> inputs   = typeDef.Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                PinDef pin = inputs[i];
                if (!ComfyParamRender.IsEditable(pin)) continue;
                GuiParam(workflow, key, pin, node.@params);
                rendered++;
            }

            if (rendered == 0)
                ig.TextDisabled("No editable parameters");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    /// <summary>Render a single parameter: label + full-width widget.</summary>
    private void GuiParam(WorkflowGraph workflow, NodeKey node, PinDef pin, IReadOnlyDictionary<string, NodeValue> parameters)
    {
        ig.PushID(pin.Name);
        try
        {
            ParamEditContext ctx = ComfyParamRender.CreateEditContext(workflow, node, parameters);
            _params.GuiParamLabel(pin);
            GuiBrowseButton(pin);
            _params.GuiParamControl(ctx, pin);
            ig.Spacing();
        }
        finally
        {
            ig.PopID();
        }
    }

    private void GuiBrowseButton(PinDef pin)
    {
        if (!ComfyParamRender.LooksLikeModelParam(pin))
            return;

        ig.SameLine();
        if (!ig.SmallButton("Browse")) return;
        _modelBrowser.RequestRefreshIfStale();
        App.OpenWindow(_modelBrowser);
        log.TraceEffect("properties.model_browser", $"pin={pin.Name}");
    }
}
