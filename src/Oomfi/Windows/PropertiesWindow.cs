using Oomfi.Platform.Graph;
using Oomfi.Platform.Render;

using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;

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
/// Reads selected_nodes from the NodeEditorWidget each frame. When multiple
/// nodes are selected, shows properties for the first one. Parameters are
/// filtered to exclude connection-only types (IMAGE, MODEL, etc.) that have
/// no sensible inline editor — those are wired via edges in the graph.
///
/// Future extraction target: move to vibekit as a proper inspector for an
/// app-wide selection model once selection is no longer node-editor local.
///
/// Composes a <see cref="ParamSurface"/> for the actual widget
/// rendering — the surface owns multiline editor state and the typed widget
/// dispatch vocabulary.
/// </summary>
public sealed class PropertiesWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.properties");

    private readonly ParamSurface _params;

    public override string  Title => "Properties";
    public override string? Icon  => null;

    public PropertiesWindow(OomfiApp app) : base(app)
    {
        _params = new ParamSurface("Properties",
            () => app.ActiveWorkflow);
    }

    public override void GUI_Inside()
    {
        _params.BeginFrame();
        try
        {
            NodesWindow?      editor = App.editor;
            NodeEditorWidget? widget = editor?.ActiveWidget;
            if (widget is null)
            {
                ig.TextDisabled("No editor active");
                return;
            }

            WorkflowGraph? workflow = App.Workflow;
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

            NodeDef? typeDef = App.ResolveNodeDef(workflow, node.typeId);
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
                if (!ComfyParamSurfaceHelpers.IsEditable(pin)) continue;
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
            ParamEditContext ctx = ComfyParamSurfaceHelpers.CreateEditContext(workflow, node, parameters);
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
        ModelBrowserWindow? browser = App.modelBrowser;
        if (browser is null || !ComfyParamSurfaceHelpers.LooksLikeModelParam(pin))
            return;

        ig.SameLine();
        if (!ig.SmallButton("Browse")) return;
        browser.RequestRefreshIfStale();
        App.OpenWindow(browser);
        log.TraceEffect("properties.model_browser", $"pin={pin.Name}");
    }
}
