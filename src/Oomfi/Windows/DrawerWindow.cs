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
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.drawer");

    private readonly ParamSurface _params;
    private string? _lastWorkflowTrace;
    private bool? _lastShowMetaTrace;
    private DrawerWindowConfig _layout = new();

    public DrawerWindow(OomfiApp app) : base(app, "Drawer")
    {
        _params = new ParamSurface("Drawer",
            workflowScopeFn: () => app.ActiveWorkflowId);
    }

    public override void GuiInside()
    {
        _params.BeginFrame();
        try
        {
            var workflow = App.Workflow;
            TraceWorkflowTarget(workflow);
            if (workflow is null)
            {
                ImGui.TextDisabled("No workflow loaded");
                return;
            }

            GuiSettingsPopup();

            var shown = 0;
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 0.0f));
            try
            {
                var ordered = workflow.ExecutionOrderNodeIds();
                for (var i = 0; i < ordered.Count; i++)
                {
                    var nodeId = ordered[i];
                    var node = workflow.GetNode(nodeId);
                    if (node is null) continue;
                    var typeDef = workflow.GetNodeType(node.typeId);
                    if (typeDef is null) continue;

                    var inputs = new List<PinDef>();
                    for (var j = 0; j < typeDef.Inputs.Count; j++)
                    {
                        var pin = typeDef.Inputs[j];
                        if (ComfyParamSurfaceHelpers.IsEditable(pin)) inputs.Add(pin);
                    }
                    if (inputs.Count == 0) continue;

                    shown++;
                    var title = string.IsNullOrEmpty(typeDef.Label) ? node.typeId : typeDef.Label;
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

    public override JsonObject? CaptureLayoutState() => new()
    {
        ["show_node_meta"] = _layout.ShowNodeMeta,
    };

    public override object? DecodeLayoutState(JsonObject config) => DecodeLayout(config);

    public override void RestoreLayoutState(object? config)
    {
        _layout = config switch
        {
            DrawerWindowConfig state => state,
            JsonObject obj => DecodeLayout(obj),
            IReadOnlyDictionary<string, object?> legacy => DecodeLayout(legacy),
            _ => new DrawerWindowConfig(),
        };
        _trace.TraceEvent("drawer.window.layout.restored",
            $"show_meta={_layout.ShowNodeMeta}");
    }

    private void TraceWorkflowTarget(WorkflowGraph? workflow)
    {
        var workflowId = App.ActiveWorkflowId;
        if (_lastWorkflowTrace == workflowId) return;
        var nodeCount = workflow?.GetNodes().Count ?? 0;
        _trace.TraceTransition(
            "drawer.workflow",
            from: _lastWorkflowTrace ?? "<none>",
            to: workflowId ?? "<none>");
        _trace.TraceEvent(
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
            var showMeta = _layout.ShowNodeMeta;
            if (ImGui.Checkbox("Show ID / Type line", ref showMeta))
            {
                _trace.TraceTransition(
                    "drawer.show_meta",
                    from: _layout.ShowNodeMeta ? "on" : "off",
                    to: showMeta ? "on" : "off");
                _lastShowMetaTrace = showMeta;
                _layout = _layout with { ShowNodeMeta = showMeta };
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
    private void GuiNodeCard(WorkflowGraph workflow, string nodeId, string nodeTypeId,
                             string title, IReadOnlyList<PinDef> inputs,
                             Dictionary<string, object?> parameters)
    {
        var labelWidth = 96.0f;
        for (var i = 0; i < inputs.Count; i++)
            labelWidth = MathF.Max(labelWidth, ImGui.CalcTextSize(inputs[i].Name).X + 18.0f);

        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 0.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vec2(12.0f, 10.0f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 6.0f));
        try
        {
            var ctx = ComfyParamSurfaceHelpers.CreateEditContext(workflow, nodeId, parameters);
            CardGrid.BeginChildCard($"##drawer_card_{nodeId}");
            try
            {
                ImGui.TextUnformatted(title);
                if (_layout.ShowNodeMeta)
                {
                    var meta = $"ID: {nodeId}";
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
                        for (var i = 0; i < inputs.Count; i++)
                        {
                            var pin = inputs[i];
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            _params.GuiParamLabel(pin, inline: true);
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

    private static DrawerWindowConfig DecodeLayout(IReadOnlyDictionary<string, object?> raw)
    {
        if (!raw.TryGetValue("show_node_meta", out var value) || value is null)
            return new DrawerWindowConfig();
        if (value is bool b) return new DrawerWindowConfig(b);
        if (value is JsonElement { ValueKind: JsonValueKind.True }) return new DrawerWindowConfig(true);
        if (value is JsonElement { ValueKind: JsonValueKind.False }) return new DrawerWindowConfig(false);
        return new DrawerWindowConfig(bool.TryParse(value.ToString(), out var parsed) && parsed);
    }

    private static DrawerWindowConfig DecodeLayout(JsonObject raw)
    {
        if (!raw.TryGetPropertyValue("show_node_meta", out var value) || value is null)
            return new DrawerWindowConfig();
        if (value.GetValueKind() == JsonValueKind.True) return new DrawerWindowConfig(true);
        if (value.GetValueKind() == JsonValueKind.False) return new DrawerWindowConfig(false);
        return new DrawerWindowConfig(bool.TryParse(value.ToString(), out var parsed) && parsed);
    }
}

/// <summary>Per-window layout config stored under the window's layout slot.</summary>
public sealed record DrawerWindowConfig(bool ShowNodeMeta = false);
