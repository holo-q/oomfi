namespace Oomfi.Platform;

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
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.comfy.renderer");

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
            var offsetPx = ParentPx + RowGapPx + ItemGapPx + idx * ChildRowPx;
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
        var           baseFontPx = MathF.Max(1.0f, ImGui.GetFontSize());
        zoom = MathF.Max(1e-6f, zoom);
        var itemGap = MathF.Max(0.0f, style.ItemSpacing.Y);
        rowGap = MathF.Max(0.0f, rowGap);
        var childCount = DynamicComboInputs(pin, value).Count;

        // Match Python's bucketed overlay-height law: the overlay font snaps
        // to integer pixels, so body reservation must use that same snapped
        // content height before converting back into world units.
        var fontPx    = MathF.Max(1.0f, MathF.Round(baseFontPx * zoom));
        var frameHPx  = fontPx + style.FramePadding.Y * 2.0f * zoom;
        var itemGapPx = itemGap * zoom;
        var rowGapPx  = rowGap * zoom;
        var parentPx  = frameHPx + itemGapPx;
        var childRowPx = childCount > 0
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
        var             rowGap    = MathF.Max(0.0f, style.widget.rowGap);
        var             pinRadius = MathF.Max(1.0f, style.pin.radius);
        var             pinColW   = MathF.Max(style.widget.pinColumnWidth, pinRadius * 2.0f + 2.0f);
        var             labelW    = style.widget.labelMinWidth;
        var             inlineGap = MathF.Max(0.0f, style.widget.inlineGap);

        GraphNode? node = widget.Model.GetNode(nodeId);
        if (node is null) return (pinColW, labelW, inlineGap, rowGap);
        NodeTypeDef? tdef = widget.Model.GetNodeType(node.typeId);
        if (tdef is null) return (pinColW, labelW, inlineGap, rowGap);

        (List<PinDef> Slot, List<PinDef> Widget) partition = widget.Render.PartitionRenderedInputs(nodeId, tdef.Inputs);
        for (var i = 0; i < partition.Widget.Count; i++)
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
        (var pinColW, var labelW, var inlineGap, var rowGap) = GetDynamicComboLaneMetrics(node.id, widget);
        (var optionKey, IReadOnlyList<PinDef> childInputs)   = ResolvedDynamicComboBranch(pin, value);
        if (childInputs.Count == 0) return;

        var           labelX    = controlMin.X - labelW - inlineGap;
        var           rowH      = layout.RowHeightWorld;
        var           textLineH = ImGui.GetTextLineHeight();
        var           textYPad  = MathF.Max(0.0f, (rowH - textLineH) * 0.5f);
        var           textCol   = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        ImDrawListPtr drawList  = ImGui.GetWindowDrawList();

        for (var i = 0; i < childInputs.Count; i++)
        {
            PinDef child = childInputs[i];
            var    rowY  = layout.ChildWorldY(controlMin.Y, i);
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
        NodeEditorOverlayHost? overlayHost = null,
        Action<string, NodeValue>? setParam = null)
    {
        _ = overlayHost;

        IReadOnlyList<DynamicComboOption> options = DynamicComboOptions(parent);
        if (options.Count == 0) return false;

        ComfyValue? currentValue                   = ComfyParamSurface.ParamValue(ctx.Parameters, parent.Name) ?? ComfyParamSurfaceHelpers.ToComfyValue(parent.Default);
        var         preview                        = ResolveDynamicComboOption(parent, currentValue)?.Key;
        if (string.IsNullOrEmpty(preview)) preview = options[0].Key;

        var changed = false;
        if (ImGui.BeginCombo($"##dyncombo_{ctx.NodeId}_{parent.Name}", preview))
        {
            try
            {
                for (var i = 0; i < options.Count; i++)
                {
                    DynamicComboOption option   = options[i];
                    var                selected = option.Key == preview;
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
        _trace.TraceEvent(
            "nodes.editor.widget.dynamic_combo",
            $"node={ctx.NodeId} pin={parent.Name} branch={resolved.Key} children={resolved.Children.Count}");

        for (var i = 0; i < resolved.Children.Count; i++)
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

        // TODO[integration]: waiting on Vibekit.Nodes.CanvasOverlayManager.RenderNodeOverlay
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
        var         wid   = $"##dyncombo_{ctx.NodeId}_{pin.Name}";

        if (pin.Options is { Count: > 0 })
        {
            var preview                      = ComfyParamSurfaceHelpers.DisplayString(value);
            if (preview.Length == 0) preview = pin.Options[0];
            if (ImGui.BeginCombo(wid, preview))
            {
                try
                {
                    for (var i = 0; i < pin.Options.Count; i++)
                    {
                        var item     = pin.Options[i];
                        var selected = item == preview;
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
                var f   = ComfyWidgets.CoerceFloat(value);
                var min = pin.MinValue ?? 0.0f;
                var max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 0.05f, min, max))
                    CommitParam(ctx, pin.Name, new ComfyValue.Number(f, false), setParam);
                break;
            }
            case "INT":
            {
                var f   = (float)ComfyWidgets.CoerceInt(value);
                var min = pin.MinValue ?? 0.0f;
                var max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 1.0f, min, max, "%.0f"))
                    CommitParam(ctx, pin.Name, new ComfyValue.Number((int)MathF.Round(f), true), setParam);
                break;
            }
            case "BOOLEAN":
            {
                var b = value is ComfyValue.Bool { Value: true };
                if (ImGui.Checkbox(wid, ref b))
                    CommitParam(ctx, pin.Name, new ComfyValue.Bool(b), setParam);
                break;
            }
            case "STRING":
            {
                var text = ComfyParamSurfaceHelpers.DisplayString(value);
                if (pin.Multiline)
                {
                    var h = pin.MultilineHeight is > 0.0f ? pin.MultilineHeight.Value : 80.0f;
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
        ctx.Host.SetNodeParam(ctx.NodeId, key, value);
    }

    private static IReadOnlyList<DynamicComboOption> DynamicComboOptions(PinDef pin) =>
        ComfyWidgets.GetDynamicComboOptions(pin);

    private static IReadOnlyList<PinDef> DynamicComboInputs(PinDef pin, ComfyValue? value)
        => ResolveDynamicComboOption(pin, value)?.Inputs ?? [];

    private static DynamicComboOption? ResolveDynamicComboOption(PinDef pin, ComfyValue? value)
        => ComfyWidgets.ResolveDynamicComboOption(pin, value);
}
