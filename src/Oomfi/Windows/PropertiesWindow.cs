namespace Oomfi;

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
            () => app.ActiveWorkflowId);
    }

    public override void GUI_Inside()
    {
        _params.BeginFrame();
        try
        {
            NodesWindow?      editor = App.WindowSet.editor;
            NodeEditorWidget? widget = editor?.ActiveWidget;
            if (widget is null)
            {
                ImGui.TextDisabled("No editor active");
                return;
            }

            WorkflowGraph? workflow = App.Workflow;
            if (workflow is null)
            {
                ImGui.TextDisabled("No workflow loaded");
                return;
            }

            List<string> selectedNodes = widget.SelectedNodes;
            if (selectedNodes.Count == 0)
            {
                ImGui.TextDisabled("Select a node to edit properties");
                return;
            }

            string        nodeId = selectedNodes[0];
            GraphNode? node   = workflow.GetNode(nodeId);
            if (node is null)
            {
                ImGui.TextDisabled($"Node {nodeId} not found");
                log.TraceWarn("properties.node_missing", $"node={nodeId}");
                return;
            }

            NodeTypeDef? typeDef = workflow.GetNodeType(node.typeId);
            string label = typeDef is null || string.IsNullOrEmpty(typeDef.Label)
                ? node.typeId
                : typeDef.Label;

            ImGui.TextUnformatted(label);
            ImGui.TextDisabled($"ID: {nodeId}  Type: {node.typeId}");
            if (typeDef is not null && !string.IsNullOrWhiteSpace(typeDef.Description))
            {
                string description = typeDef.Description
                    .Replace("[missing-node] ", "", StringComparison.Ordinal)
                    .Trim();
                if (description.Length > 0)
                    ImGui.TextWrapped(description);
            }
            ImGui.Separator();

            if (typeDef is null)
            {
                ImGui.TextDisabled("No type definition available");
                return;
            }

            int          rendered = 0;
            List<PinDef> inputs   = typeDef.Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                PinDef pin = inputs[i];
                if (!ComfyParamSurfaceHelpers.IsEditable(pin)) continue;
                GuiParam(workflow, nodeId, pin, node.@params);
                rendered++;
            }

            if (rendered == 0)
                ImGui.TextDisabled("No editable parameters");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    /// <summary>Render a single parameter: label + full-width widget.</summary>
    private void GuiParam(WorkflowGraph workflow, string nodeId, PinDef pin, IReadOnlyDictionary<string, NodeValue> parameters)
    {
        ImGui.PushID(pin.Name);
        try
        {
            ParamEditContext ctx = ComfyParamSurfaceHelpers.CreateEditContext(workflow, nodeId, parameters);
            _params.GuiParamLabel(pin);
            GuiBrowseButton(pin);
            _params.GuiParamControl(ctx, pin);
            ImGui.Spacing();
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void GuiBrowseButton(PinDef pin)
    {
        ModelBrowserWindow? browser = App.WindowSet.modelBrowser;
        if (browser is null || !ComfyParamSurfaceHelpers.LooksLikeModelParam(pin))
            return;

        ImGui.SameLine();
        if (!ImGui.SmallButton("Browse")) return;
        browser.RequestRefreshIfStale();
        App.OpenWindow(browser);
        log.TraceEffect("properties.model_browser", $"pin={pin.Name}");
    }
}
