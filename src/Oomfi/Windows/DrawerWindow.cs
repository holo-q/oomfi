using System.Text.Json.Nodes;
using Vibekit.Core.Widgets;

namespace Oomfi;

/// <summary>
/// Drawer window — linear workflow controls in derived execution order.
///
/// This is oomfi's non-graph presentation of a workflow. v1 keeps the
/// ordering derived and deterministic instead of user-reorderable so Bench
/// can land on a coherent substrate before introducing more opinionated
/// control surfaces.
///
/// Composes a <see cref="ParamSurface"/> for parameter widget
/// rendering — no longer inherits from PropertiesWindow. Each surface
/// maintains independent multiline editor state (cursor, selection, undo)
/// while sharing the same ComfyUI widget vocabulary.
/// </summary>
public sealed class DrawerWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.drawer");

    private readonly ParamSurface       _params;
    private          string?            _lastWorkflowTrace;
    private          bool?              _lastShowMetaTrace;
    private          DrawerWindowConfig _layout = new();

    public override string  Title => "Drawer";
    public override string? Icon  => null;

    public DrawerWindow(OomfiApp app) : base(app)
    {
        _params = new ParamSurface("Drawer",
            () => app.ActiveWorkflowId);
    }

    public override void GUI_Inside()
    {
        _params.BeginFrame();
        try
        {
            WorkflowGraph? workflow = App.Workflow;
            TraceWorkflowTarget(workflow);
            if (workflow is null)
            {
                ImGui.TextDisabled("No workflow loaded");
                return;
            }

            GuiSettingsPopup();

            int shown = 0;
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 0.0f));
            try
            {
                List<string> ordered = workflow.ExecutionOrderNodeIds();
                for (int i = 0; i < ordered.Count; i++)
                {
                    string        nodeId = ordered[i];
                    GraphNode? node   = workflow.GetNode(nodeId);
                    if (node is null) continue;
                    NodeTypeDef? typeDef = workflow.GetNodeType(node.typeId);
                    if (typeDef is null) continue;

                    List<PinDef> inputs = new();
                    for (int j = 0; j < typeDef.Inputs.Count; j++)
                    {
                        PinDef pin = typeDef.Inputs[j];
                        if (ComfyParamSurfaceHelpers.IsEditable(pin)) inputs.Add(pin);
                    }
                    if (inputs.Count == 0) continue;

                    shown++;
                    string title = string.IsNullOrEmpty(typeDef.Label) ? node.typeId : typeDef.Label;
                    GuiNodeCard(workflow, nodeId, node.typeId, title, inputs, node.@params);
                }
            }
            finally
            {
                ImGui.PopStyleVar();
            }

            if (shown == 0)
                ImGui.TextDisabled("No linear controls in this workflow");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    public override JsonObject? CaptureLayoutState() => _layout.ToJsonObject();

    public override ILayoutState? DecodeLayoutState(JsonObject config) => DecodeLayout(config);

    public override void RestoreLayoutState(ILayoutState? state)
    {
        _layout = state as DrawerWindowConfig ?? new DrawerWindowConfig();
        _log.TraceEvent("drawer.window.layout.restored",
            $"show_meta={_layout.ShowNodeMeta}");
    }

    private void TraceWorkflowTarget(WorkflowGraph? workflow)
    {
        string? workflowId = App.ActiveWorkflowId;
        if (_lastWorkflowTrace == workflowId) return;
        int nodeCount = workflow?.GetNodes().Count ?? 0;
        _log.TraceTransition(
            "drawer.workflow",
            _lastWorkflowTrace ?? "<none>",
            workflowId ?? "<none>");
        _log.TraceEvent(
            "drawer.workflow.target",
            $"workflow_id={workflowId ?? "<none>"} label={App.Workspace.GetLabel(workflowId)} node_count={nodeCount}");
        _lastWorkflowTrace = workflowId;
    }

    private void GuiSettingsPopup()
    {
        if (ImGui.SmallButton("Settings"))
            ImGui.OpenPopup("##drawer_settings");
        if (!ImGui.BeginPopup("##drawer_settings")) return;
        try
        {
            bool showMeta = _layout.ShowNodeMeta;
            if (ImGui.Checkbox("Show ID / Type line", ref showMeta))
            {
                _log.TraceTransition(
                    "drawer.show_meta",
                    _layout.ShowNodeMeta ? "on" : "off",
                    showMeta ? "on" : "off");
                _lastShowMetaTrace = showMeta;
                _layout            = _layout with { ShowNodeMeta = showMeta };
            }
        }
        finally
        {
            ImGui.EndPopup();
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
    private void GuiNodeCard(WorkflowGraph workflow,
                             string nodeId,
                             string nodeTypeId,
                             string title,
                             IReadOnlyList<PinDef> inputs,
                             IReadOnlyDictionary<string, NodeValue> parameters)
    {
        float labelWidth = 96.0f;
        for (int i = 0; i < inputs.Count; i++)
            labelWidth = MathF.Max(labelWidth, ImGui.CalcTextSize(inputs[i].Name).X + 18.0f);

        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vec2(12.0f, 10.0f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 6.0f));
        try
        {
            ParamEditContext ctx = ComfyParamSurfaceHelpers.CreateEditContext(workflow, nodeId, parameters);
            CardGrid.BeginChildCard($"##drawer_card_{nodeId}");
            try
            {
                ImGui.TextUnformatted(title);
                if (_layout.ShowNodeMeta)
                {
                    string meta                      = $"ID: {nodeId}";
                    if (title != nodeTypeId) meta = $"{meta}  Type: {nodeTypeId}";
                    ImGui.TextDisabled(meta);
                    ImGui.Separator();
                }

                if (ImGui.BeginTable($"##drawer_params_{nodeId}", 2, ImGuiTableFlags.SizingFixedFit))
                {
                    try
                    {
                        ImGui.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                        ImGui.TableSetupColumn("ctrl", ImGuiTableColumnFlags.WidthStretch);
                        for (int i = 0; i < inputs.Count; i++)
                        {
                            PinDef pin = inputs[i];
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            _params.GuiParamLabel(pin, true);
                            ImGui.TableNextColumn();
                            ImGui.PushID(pin.Name);
                            try
                            {
                                _params.GuiParamControl(ctx, pin);
                            }
                            finally
                            {
                                ImGui.PopID();
                            }
                        }
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                }
            }
            finally
            {
                CardGrid.EndChildCard();
            }
        }
        finally
        {
            ImGui.PopStyleVar(4);
        }
    }

    private static DrawerWindowConfig DecodeLayout(JsonObject raw)
    {
        if (!raw.TryGetPropertyValue("show_node_meta", out JsonNode? value) || value is null)
            return new DrawerWindowConfig();
        if (value.GetValueKind() == JsonValueKind.True) return new DrawerWindowConfig(true);
        if (value.GetValueKind() == JsonValueKind.False) return new DrawerWindowConfig(false);
        return new DrawerWindowConfig(bool.TryParse(value.ToString(), out bool parsed) && parsed);
    }
}

/// <summary>Per-window layout config stored under the window's layout slot.</summary>
public sealed record DrawerWindowConfig(bool ShowNodeMeta = false) : ILayoutState
{
    public JsonObject ToJsonObject() =>
        new()
        {
            ["show_node_meta"] = ShowNodeMeta
        };
}
