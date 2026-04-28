using Oomfi.Platform.Graph;
using Oomfi.Platform.Ids;
using Oomfi.Platform.Render;

using Vibekit.Core.Widgets;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;
using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>
/// Drawer window — linear workflow controls in derived execution order.
///
/// This is oomfi's non-graph presentation of a workflow. v1 keeps the
/// ordering derived and deterministic instead of user-reorderable so Bench
/// can land on a coherent substrate before introducing more opinionated
/// control panels.
///
/// Composes a <see cref="ComfyParamRenderer"/> for parameter widget
/// rendering — no longer inherits from PropertiesWindow. Each renderer instance
/// maintains independent multiline editor state (cursor, selection, undo)
/// while sharing the same ComfyUI widget vocabulary.
///
/// Dependencies are injected explicitly: active workflow graph + workflow id,
/// the workflow-name resolver (for traces only), and the node-def resolver.
/// </summary>
public sealed class DrawerWindow : BaseWindow<DrawerWindowConfig>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.drawer");

    private readonly ComfyParamRenderer                         _params;
    private readonly Func<WorkflowGraph?>                       _activeWorkflow;
    private readonly Func<WorkflowId?>                          _activeWorkflowId;
    private readonly Func<WorkflowId, string?>                  _workflowName;
    private readonly Func<WorkflowGraph, NodeTypeKey, NodeDef?> _resolveNodeDef;
    private          string?                                    _lastWorkflowTrace;
    private          bool?                                      _lastShowMetaTrace;

    public override string  Title      => "Drawer";
    public override string? Icon       => null;
    public override string  StorageKey => "Drawer";

    public DrawerWindow(
        AppKit                                       app,
        Func<WorkflowGraph?>                         activeWorkflow,
        Func<WorkflowId?>                            activeWorkflowId,
        Func<WorkflowId, string?>                    workflowName,
        Func<WorkflowGraph, NodeTypeKey, NodeDef?>   resolveNodeDef)
        : base(app)
    {
        _activeWorkflow   = activeWorkflow;
        _activeWorkflowId = activeWorkflowId;
        _workflowName     = workflowName;
        _resolveNodeDef   = resolveNodeDef;
        _params           = new ComfyParamRenderer("Drawer", activeWorkflowId);
    }

    public override void GUI_Inside()
    {
        _params.BeginFrame();
        try
        {
            WorkflowGraph? workflow = _activeWorkflow();
            TraceWorkflowTarget(workflow);
            if (workflow is null)
            {
                ig.TextDisabled("No workflow loaded");
                return;
            }

            GuiSettingsPopup();

            int shown = 0;
            ig.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 0.0f));
            try
            {
                List<NodeKey> ordered = workflow.ExecutionOrderNodes();
                for (int i = 0; i < ordered.Count; i++)
                {
                    NodeKey nodeId = ordered[i];
                    GraphNode? node = workflow.GetNode(nodeId);
                    if (node is null) continue;
                    NodeDef? typeDef = _resolveNodeDef(workflow, node.typeId);
                    if (typeDef is null) continue;

                    List<PinDef> inputs = new();
                    for (int j = 0; j < typeDef.Inputs.Count; j++)
                    {
                        PinDef pin = typeDef.Inputs[j];
                        if (ComfyParamRender.IsEditable(pin)) inputs.Add(pin);
                    }
                    if (inputs.Count == 0) continue;

                    shown++;
                    string title = string.IsNullOrEmpty(typeDef.Label) ? node.typeId : typeDef.Label;
                    GuiNodeCard(workflow, node.id, node.typeId, title, inputs, node.@params);
                }
            }
            finally
            {
                ig.PopStyleVar();
            }

            if (shown == 0)
                ig.TextDisabled("No linear controls in this workflow");
        }
        finally
        {
            _params.EndFrame();
        }
    }

    private void TraceWorkflowTarget(WorkflowGraph? workflow)
    {
        WorkflowId? workflowId = _activeWorkflowId();
        string? workflowKey = workflowId?.ToString();
        if (_lastWorkflowTrace == workflowKey) return;
        int nodeCount = workflow?.GetNodes().Count ?? 0;
        string workflowLabel = workflowId is { } wid
            ? _workflowName(wid) ?? "<missing>"
            : "<none>";
        _log.TraceTransition(
            "drawer.workflow",
            _lastWorkflowTrace ?? "<none>",
            workflowKey ?? "<none>");
        _log.TraceEvent(
            "drawer.workflow.target",
            $"workflow={workflowKey ?? "<none>"} label={workflowLabel} node_count={nodeCount}");
        _lastWorkflowTrace = workflowKey;
    }

    private void GuiSettingsPopup()
    {
        if (ig.SmallButton("Settings"))
            ig.OpenPopup("##drawer_settings");
        if (!ig.BeginPopup("##drawer_settings")) return;
        try
        {
            bool showMeta = state.ShowNodeMeta;
            if (ig.Checkbox("Show ID / Type line", ref showMeta))
            {
                _log.TraceTransition(
                    "drawer.show_meta",
                    state.ShowNodeMeta ? "on" : "off",
                    showMeta ? "on" : "off");
                _lastShowMetaTrace = showMeta;
                state = state with { ShowNodeMeta = showMeta };
            }
        }
        finally
        {
            ig.EndPopup();
        }
    }

    /// <summary>
    /// Render one workflow node as a padded card in Drawer.
    ///
    /// Bench's linear mode should read like a deliberate alternate UX mode,
    /// not a raw inspector dump. Cards give each execution step a distinct
    /// container and background while keeping the existing property widgets.
    /// The per-node table makes Drawer read like a linear control sheet:
    /// labels stay on the same row as their controls, and the control column
    /// lines up across the whole node instead of drifting per widget type.
    /// </summary>
    private void GuiNodeCard(WorkflowGraph workflow,
                             NodeKey node,
                             string nodeTypeId,
                             string title,
                             IReadOnlyList<PinDef> inputs,
                             IReadOnlyDictionary<string, NodeValue> parameters)
    {
        float labelWidth = 96.0f;
        for (int i = 0; i < inputs.Count; i++)
            labelWidth = MathF.Max(labelWidth, ig.CalcTextSize(inputs[i].Name).X + 18.0f);

        ig.PushStyleVar(ImGuiStyleVar.ChildRounding, 0.0f);
        ig.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1.0f);
        ig.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vec2(12.0f, 10.0f));
        ig.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vec2(8.0f, 6.0f));
        try
        {
            ParamEditContext ctx = ComfyParamRender.CreateEditContext(workflow, node, parameters);
            CardGrid.BeginChildCard($"##drawer_card_{node}");
            try
            {
                ig.TextUnformatted(title);
                if (state.ShowNodeMeta)
                {
                    string meta                      = $"ID: {node}";
                    if (title != nodeTypeId) meta = $"{meta}  Type: {nodeTypeId}";
                    ig.TextDisabled(meta);
                    ig.Separator();
                }

                if (ig.BeginTable($"##drawer_params_{node}", 2, ImGuiTableFlags.SizingFixedFit))
                {
                    try
                    {
                        ig.TableSetupColumn("label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                        ig.TableSetupColumn("ctrl", ImGuiTableColumnFlags.WidthStretch);
                        for (int i = 0; i < inputs.Count; i++)
                        {
                            PinDef pin = inputs[i];
                            ig.TableNextRow();
                            ig.TableNextColumn();
                            _params.GuiParamLabel(pin, true);
                            ig.TableNextColumn();
                            ig.PushID(pin.Name);
                            try
                            {
                                _params.GuiParamControl(ctx, pin);
                            }
                            finally
                            {
                                ig.PopID();
                            }
                        }
                    }
                    finally
                    {
                        ig.EndTable();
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
            ig.PopStyleVar(4);
        }
    }

}

/// <summary>Per-window layout state stored under the window's layout slot.</summary>
public sealed record DrawerWindowConfig
{
    public bool ShowNodeMeta { get; init; } = false;
}
