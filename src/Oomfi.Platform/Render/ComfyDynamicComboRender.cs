using Oomfi.Platform.Graph;

using Vibekit.Nodes.CanvasIntegration;
using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Render;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Render;

/// <summary>
/// Dynamic combo widget renderer for ComfyUI pins whose selected option
/// declares dependent child inputs. Port of
/// <c>comfy_dynamic_combo_render.py</c>.
///
/// The Python path splits dynamic combos into three responsibilities:
/// layout calculation, branch child-label drawing, and a screen-space overlay
/// control pass. The C# node overlay manager is still a shell, so this file
/// keeps the same row law and branch semantics while rendering the current
/// control path directly. The overlay-specific methods are left as named
/// TODO[integration] anchors rather than faking a surface that does not exist
/// yet.
/// </summary>
public static class ComfyDynamicComboRender
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.comfy.renderer");

    // ══════════════════════════════════════════════════════════════════════
    // Layout record — shared row law between body reservation and overlay
    // ══════════════════════════════════════════════════════════════════════

    public readonly record struct DynamicComboBranchLayout(
        float Zoom,
        int ChildCount,
        float FramePx,
        float ItemGapPx,
        float RowGapPx,
        float ParentPx,
        float ChildRowPx,
        float ReservedHWorld)
    {
        public float RowHeightWorld => FramePx / Zoom;

        public float ContentHPx => ParentPx + ChildCount * ChildRowPx;

        public float ChildWorldY(float topWorldY, int idx)
        {
            float offsetPx = ParentPx + RowGapPx + ItemGapPx + idx * ChildRowPx;
            return topWorldY + offsetPx / Zoom;
        }

        public float ChildScreenY(float topScreenY, int idx) => topScreenY + ParentPx + RowGapPx + ItemGapPx + idx * ChildRowPx;
    }

    // ══════════════════════════════════════════════════════════════════════
    // Pure functions — layout computation and branch resolution
    // ══════════════════════════════════════════════════════════════════════

    public static DynamicComboBranchLayout CalcDynamicComboBranchLayout(
        PinDef pin,
        ComfyValue? value,
        float rowGap = 1.0f,
        float zoom = 1.0f)
    {
        ImGuiStylePtr style      = ImGui.GetStyle();
        float           baseFontPx = MathF.Max(1.0f, ImGui.GetFontSize());
        zoom = MathF.Max(1e-6f, zoom);
        float itemGap = MathF.Max(0.0f, style.ItemSpacing.Y);
        rowGap = MathF.Max(0.0f, rowGap);
        int childCount = DynamicComboInputs(pin, value).Count;

        // Match Python's bucketed overlay-height law: the overlay font snaps
        // to integer pixels, so body reservation must use that same snapped
        // content height before converting back into world units.
        float fontPx    = MathF.Max(1.0f, MathF.Round(baseFontPx * zoom));
        float frameHPx  = fontPx + style.FramePadding.Y * 2.0f * zoom;
        float itemGapPx = itemGap * zoom;
        float rowGapPx  = rowGap * zoom;
        float parentPx  = frameHPx + itemGapPx;
        float childRowPx = childCount > 0
            ? rowGapPx + itemGapPx + frameHPx + itemGapPx
            : 0.0f;

        return new DynamicComboBranchLayout(
            zoom,
            childCount,
            frameHPx,
            itemGapPx,
            rowGapPx,
            parentPx,
            childRowPx,
            (parentPx + childCount * childRowPx) / zoom);
    }

    public static (string Key, IReadOnlyList<PinDef> Children) ResolvedDynamicComboBranch(
        PinDef pin,
        ComfyValue? value)
    {
        DynamicComboOption? option = ResolveDynamicComboOption(pin, value);
        if (option is null) return ("<none>", []);
        if (!string.IsNullOrEmpty(option.Key)) return (option.Key, option.Inputs);
        return ("<selected>", option.Inputs);
    }

    // ══════════════════════════════════════════════════════════════════════
    // Lane metrics — measure inline widget column widths
    // ══════════════════════════════════════════════════════════════════════

    public static (float PinColumnWidth, float LabelWidth, float InlineGap, float RowGap)
        GetDynamicComboLaneMetrics(string nodeId, NodeEditorWidget? widget)
    {
        if (widget is null) return (12.0f, 80.0f, 5.0f, 1.0f);

        NodeEditorStyle style     = widget.Style;
        float             rowGap    = MathF.Max(0.0f, style.widget.rowGap);
        float             pinRadius = MathF.Max(1.0f, style.pin.radius);
        float             pinColW   = MathF.Max(style.widget.pinColumnWidth, pinRadius * 2.0f + 2.0f);
        float             labelW    = style.widget.labelMinWidth;
        float             inlineGap = MathF.Max(0.0f, style.widget.inlineGap);

        NodeKey nodeKey = NodeKey.New(nodeId);
        GraphNode? node = widget.Model.GetNode(nodeKey);
        if (node is null) return (pinColW, labelW, inlineGap, rowGap);
        NodeDef? tdef = widget.ResolveNodeDef(node.typeId);
        if (tdef is null) return (pinColW, labelW, inlineGap, rowGap);

        (List<PinDef> Slot, List<PinDef> Widget) partition = widget.Render.PartitionRenderedInputs(nodeKey, tdef.Inputs);
        for (int i = 0; i < partition.Widget.Count; i++)
        {
            PinDef p = partition.Widget[i];
            if (p.Multiline || p.WidgetBlock) continue;
            labelW = MathF.Max(labelW, widget.Render.MeasureTextWidth(p.Name));
        }
        return (pinColW, labelW, inlineGap, rowGap);
    }

    // ══════════════════════════════════════════════════════════════════════
    // Body labels — draw branch child labels in world-space node body
    // ══════════════════════════════════════════════════════════════════════

    public static void DrawDynamicComboBodyLabels(
        GraphNode node,
        PinDef pin,
        ComfyValue? value,
        Vec2 controlMin,
        DynamicComboBranchLayout layout,
        NodeEditorWidget? widget)
    {
        if (widget is null || layout.ChildCount <= 0) return;
        (float pinColW, float labelW, float inlineGap, float rowGap) = GetDynamicComboLaneMetrics(node.id, widget);
        (string optionKey, IReadOnlyList<PinDef> childInputs)   = ResolvedDynamicComboBranch(pin, value);
        if (childInputs.Count == 0) return;

        float           labelX    = controlMin.X - labelW - inlineGap;
        float           rowH      = layout.RowHeightWorld;
        float           textLineH = ImGui.GetTextLineHeight();
        float           textYPad  = MathF.Max(0.0f, (rowH - textLineH) * 0.5f);
        uint           textCol   = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        ImDrawListPtr drawList  = ImGui.GetWindowDrawList();

        for (int i = 0; i < childInputs.Count; i++)
        {
            PinDef child = childInputs[i];
            float    rowY  = layout.ChildWorldY(controlMin.Y, i);
            drawList.AddText(new Vec2(labelX, rowY + textYPad), textCol, child.Name);
            if (!string.IsNullOrEmpty(child.Tooltip) &&
                ImGui.IsMouseHoveringRect(
                    new Vec2(labelX, rowY),
                    new Vec2(controlMin.X - inlineGap, rowY + rowH),
                    true))
                ImGui.SetTooltip(child.Tooltip);
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    // Control rendering
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>Render a dynamic-combo pin and its active branch's child pins.</summary>
    public static bool GuiDynamicCombo(
        ParamEditContext ctx,
        PinDef parent,
        CanvasOverlayHost? overlayHost = null,
        Action<string, NodeValue>? setParam = null)
    {
        _ = overlayHost;

        IReadOnlyList<DynamicComboOption> options = DynamicComboOptions(parent);
        if (options.Count == 0) return false;

        ComfyValue? currentValue                   = ComfyParamSurface.ParamValue(ctx.Parameters, parent.Name) ?? ComfyParamSurfaceHelpers.ToComfyValue(parent.Default);
        string?     preview                        = ResolveDynamicComboOption(parent, currentValue)?.Key;
        if (string.IsNullOrEmpty(preview)) preview = options[0].Key;

        bool changed = false;
        if (ImGui.BeginCombo($"##dyncombo_{ctx.Node}_{parent.Name}", preview))
        {
            try
            {
                for (int i = 0; i < options.Count; i++)
                {
                    DynamicComboOption option   = options[i];
                    bool                selected = option.Key == preview;
                    if (ImGui.Selectable(option.Key, selected))
                    {
                        currentValue = new ComfyValue.Text(option.Key);
                        changed      = true;
                    }
                    if (selected) ImGui.SetItemDefaultFocus();
                }
            }
            finally
            {
                ImGui.EndCombo();
            }
        }

        if (changed)
            CommitParam(ctx, parent.Name, currentValue, setParam);

        (string Key, IReadOnlyList<PinDef> Children) resolved = ResolvedDynamicComboBranch(parent, currentValue);
        _log.TraceEvent(
            "nodes.editor.widget.dynamic_combo",
            $"node={ctx.Node} pin={parent.Name} branch={resolved.Key} children={resolved.Children.Count}");

        for (int i = 0; i < resolved.Children.Count; i++)
        {
            PinDef child = resolved.Children[i];
            ImGui.Spacing();
            ImGui.TextDisabled(child.Name);
            if (!string.IsNullOrEmpty(child.Tooltip) && ImGui.IsItemHovered())
                ImGui.SetTooltip(child.Tooltip);
            ImGui.SameLine();
            ImGui.PushItemWidth(-1.0f);
            try
            {
                RenderChildControl(ctx, child, setParam);
            }
            finally
            {
                ImGui.PopItemWidth();
            }
        }

        // TODO[integration]: waiting on Vibekit.Widgets.Nodes.CanvasOverlayManager.RenderNodeOverlay
        // and EditorWidgets.DrawInputRow to restore Python's
        // gui_dynamic_combo_overlay_control screen-space overlay path; see
        // comfy_dynamic_combo_render.py:211.
        return true;
    }

    private static void RenderChildControl(
        ParamEditContext ctx,
        PinDef pin,
        Action<string, NodeValue>? setParam)
    {
        ComfyValue? value = ComfyParamSurface.ParamValue(ctx.Parameters, pin.Name) ?? ComfyParamSurfaceHelpers.ToComfyValue(pin.Default);
        string         wid   = $"##dyncombo_{ctx.Node}_{pin.Name}";

        if (pin.Options is { Count: > 0 })
        {
            string preview                      = ComfyParamSurfaceHelpers.DisplayString(value);
            if (preview.Length == 0) preview = pin.Options[0];
            if (ImGui.BeginCombo(wid, preview))
            {
                try
                {
                    for (int i = 0; i < pin.Options.Count; i++)
                    {
                        string item     = pin.Options[i];
                        bool selected = item == preview;
                        if (ImGui.Selectable(item, selected))
                            CommitParam(ctx, pin.Name, new ComfyValue.Text(item), setParam);
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
            return;
        }

        switch (pin.TypeName)
        {
            case "FLOAT":
            {
                float f   = ComfyWidgets.CoerceFloat(value);
                float min = pin.MinValue ?? 0.0f;
                float max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 0.05f, min, max))
                    CommitParam(ctx, pin.Name, new ComfyValue.Number(f, false), setParam);
                break;
            }
            case "INT":
            {
                float f   = (float)ComfyWidgets.CoerceInt(value);
                float min = pin.MinValue ?? 0.0f;
                float max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 1.0f, min, max, "%.0f"))
                    CommitParam(ctx, pin.Name, new ComfyValue.Number((int)MathF.Round(f), true), setParam);
                break;
            }
            case "BOOLEAN":
            {
                bool b = value is ComfyValue.Bool { Value: true };
                if (ImGui.Checkbox(wid, ref b))
                    CommitParam(ctx, pin.Name, new ComfyValue.Bool(b), setParam);
                break;
            }
            case "STRING":
            {
                string? text = ComfyParamSurfaceHelpers.DisplayString(value);
                if (pin.Multiline)
                {
                    float h = pin.MultilineHeight is > 0.0f ? pin.MultilineHeight.Value : 80.0f;
                    if (ImGui.InputTextMultiline(wid, ref text, 4096, new Vec2(0.0f, h)))
                        CommitParam(ctx, pin.Name, new ComfyValue.Text(text), setParam);
                }
                else if (ImGui.InputText(wid, ref text, 4096))
                {
                    CommitParam(ctx, pin.Name, new ComfyValue.Text(text), setParam);
                }
                break;
            }
            default:
                ImGui.TextDisabled(ComfyParamSurfaceHelpers.DisplayString(value));
                break;
        }
    }

    private static void CommitParam(
        ParamEditContext ctx,
        string key,
        ComfyValue? value,
        Action<string, NodeValue>? setParam)
    {
        if (setParam is not null)
        {
            setParam(key, ComfyParamSurfaceHelpers.ToNodeValue(value));
            return;
        }
        ctx.Host.SetNodeParam(ctx.Node, key, value);
    }

    private static IReadOnlyList<DynamicComboOption> DynamicComboOptions(PinDef pin) =>
        ComfyWidgets.GetDynamicComboOptions(pin);

    private static IReadOnlyList<PinDef> DynamicComboInputs(PinDef pin, ComfyValue? value)
        => ResolveDynamicComboOption(pin, value)?.Inputs ?? [];

    private static DynamicComboOption? ResolveDynamicComboOption(PinDef pin, ComfyValue? value)
        => ComfyWidgets.ResolveDynamicComboOption(pin, value);
}
