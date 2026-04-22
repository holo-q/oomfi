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

        public float ChildScreenY(float topScreenY, int idx)
        {
            return topScreenY + ParentPx + RowGapPx + ItemGapPx + idx * ChildRowPx;
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    // Pure functions — layout computation and branch resolution
    // ══════════════════════════════════════════════════════════════════════

    public static DynamicComboBranchLayout CalcDynamicComboBranchLayout(
        PinDef pin,
        object? value,
        float rowGap = 1.0f,
        float zoom = 1.0f)
    {
        var style = ImGui.GetStyle();
        var baseFontPx = MathF.Max(1.0f, ImGui.GetFontSize());
        zoom = MathF.Max(1e-6f, zoom);
        var itemGap = MathF.Max(0.0f, style.ItemSpacing.Y);
        rowGap = MathF.Max(0.0f, rowGap);
        var childCount = DynamicComboInputs(pin, value).Count;

        // Match Python's bucketed overlay-height law: the overlay font snaps
        // to integer pixels, so body reservation must use that same snapped
        // content height before converting back into world units.
        var fontPx = MathF.Max(1.0f, MathF.Round(baseFontPx * zoom));
        var frameHPx = fontPx + style.FramePadding.Y * 2.0f * zoom;
        var itemGapPx = itemGap * zoom;
        var rowGapPx = rowGap * zoom;
        var parentPx = frameHPx + itemGapPx;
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
        object? value)
    {
        var option = ResolveDynamicComboOption(pin, value);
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

        var style = widget.Style;
        var rowGap = MathF.Max(0.0f, style.widget.rowGap);
        var pinRadius = MathF.Max(1.0f, style.pin.radius);
        var pinColW = MathF.Max(style.widget.pinColumnWidth, pinRadius * 2.0f + 2.0f);
        var labelW = style.widget.labelMinWidth;
        var inlineGap = MathF.Max(0.0f, style.widget.inlineGap);

        var node = widget.Model.GetNode(nodeId);
        if (node is null) return (pinColW, labelW, inlineGap, rowGap);
        var tdef = widget.Model.GetNodeType(node.typeId);
        if (tdef is null) return (pinColW, labelW, inlineGap, rowGap);

        var partition = widget.Render.PartitionRenderedInputs(nodeId, tdef.Inputs);
        for (var i = 0; i < partition.Widget.Count; i++)
        {
            var p = partition.Widget[i];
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
        object? value,
        Vec2 controlMin,
        DynamicComboBranchLayout layout,
        NodeEditorWidget? widget)
    {
        if (widget is null || layout.ChildCount <= 0) return;
        var (_pinColW, labelW, inlineGap, _rowGap) = GetDynamicComboLaneMetrics(node.id, widget);
        var (_optionKey, childInputs) = ResolvedDynamicComboBranch(pin, value);
        if (childInputs.Count == 0) return;

        var labelX = controlMin.X - labelW - inlineGap;
        var rowH = layout.RowHeightWorld;
        var textLineH = ImGui.GetTextLineHeight();
        var textYPad = MathF.Max(0.0f, (rowH - textLineH) * 0.5f);
        var textCol = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var drawList = ImGui.GetWindowDrawList();

        for (var i = 0; i < childInputs.Count; i++)
        {
            var child = childInputs[i];
            var rowY = layout.ChildWorldY(controlMin.Y, i);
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
        object? workflow,
        string nodeId,
        object pin,
        Dictionary<string, object?> parameters,
        object? overlayHost = null,
        Action<string, object?>? setParam = null)
    {
        _ = overlayHost;
        if (pin is not PinDef parent) return false;

        var options = DynamicComboOptions(parent);
        if (options.Count == 0) return false;

        parameters.TryGetValue(parent.Name, out var currentValue);
        currentValue ??= parent.Default;
        var preview = ResolveDynamicComboOption(parent, currentValue)?.Key;
        if (string.IsNullOrEmpty(preview)) preview = options[0].Key;

        var changed = false;
        if (ImGui.BeginCombo($"##dyncombo_{nodeId}_{parent.Name}", preview))
        {
            try
            {
                for (var i = 0; i < options.Count; i++)
                {
                    var option = options[i];
                    var selected = option.Key == preview;
                    if (ImGui.Selectable(option.Key, selected))
                    {
                        currentValue = option.Key;
                        changed = true;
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
            CommitParam(workflow, nodeId, parent.Name, currentValue, parameters, setParam);

        var resolved = ResolvedDynamicComboBranch(parent, currentValue);
        _trace.TraceEvent(
            "nodes.editor.widget.dynamic_combo",
            $"node={nodeId} pin={parent.Name} branch={resolved.Key} children={resolved.Children.Count}");

        for (var i = 0; i < resolved.Children.Count; i++)
        {
            var child = resolved.Children[i];
            ImGui.Spacing();
            ImGui.TextDisabled(child.Name);
            if (!string.IsNullOrEmpty(child.Tooltip) && ImGui.IsItemHovered())
                ImGui.SetTooltip(child.Tooltip);
            ImGui.SameLine();
            ImGui.PushItemWidth(-1.0f);
            try
            {
                RenderChildControl(workflow, nodeId, child, parameters, setParam);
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
        object? workflow,
        string nodeId,
        PinDef pin,
        Dictionary<string, object?> parameters,
        Action<string, object?>? setParam)
    {
        parameters.TryGetValue(pin.Name, out var value);
        value ??= pin.Default;
        var wid = $"##dyncombo_{nodeId}_{pin.Name}";

        if (pin.Options is { Count: > 0 })
        {
            var preview = (value ?? pin.Options[0])?.ToString() ?? string.Empty;
            if (ImGui.BeginCombo(wid, preview))
            {
                try
                {
                    for (var i = 0; i < pin.Options.Count; i++)
                    {
                        var item = pin.Options[i];
                        var selected = item == preview;
                        if (ImGui.Selectable(item, selected))
                            CommitParam(workflow, nodeId, pin.Name, item, parameters, setParam);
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
                var f = ComfyWidgets.CoerceFloat(value);
                var min = pin.MinValue ?? 0.0f;
                var max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 0.05f, min, max))
                    CommitParam(workflow, nodeId, pin.Name, f, parameters, setParam);
                break;
            }
            case "INT":
            {
                var f = (float)ComfyWidgets.CoerceInt(value);
                var min = pin.MinValue ?? 0.0f;
                var max = pin.MaxValue ?? 0.0f;
                if (ImGui.DragFloat(wid, ref f, 1.0f, min, max, "%.0f"))
                    CommitParam(workflow, nodeId, pin.Name, (int)MathF.Round(f), parameters, setParam);
                break;
            }
            case "BOOLEAN":
            {
                var b = value is bool bb && bb;
                if (ImGui.Checkbox(wid, ref b))
                    CommitParam(workflow, nodeId, pin.Name, b, parameters, setParam);
                break;
            }
            case "STRING":
            {
                var text = value?.ToString() ?? string.Empty;
                if (pin.Multiline)
                {
                    var h = pin.MultilineHeight is > 0.0f ? pin.MultilineHeight.Value : 80.0f;
                    if (ImGui.InputTextMultiline(wid, ref text, 4096, new Vec2(0.0f, h)))
                        CommitParam(workflow, nodeId, pin.Name, text, parameters, setParam);
                }
                else if (ImGui.InputText(wid, ref text, 4096))
                {
                    CommitParam(workflow, nodeId, pin.Name, text, parameters, setParam);
                }
                break;
            }
            default:
                ImGui.TextDisabled(value?.ToString() ?? string.Empty);
                break;
        }
    }

    private static void CommitParam(
        object? workflow,
        string nodeId,
        string key,
        object? value,
        Dictionary<string, object?> parameters,
        Action<string, object?>? setParam)
    {
        parameters[key] = value;
        if (setParam is not null)
        {
            setParam(key, value);
            return;
        }
        if (workflow is INodeGraph graph)
        {
            graph.SetNodeParam(nodeId, key, value);
            return;
        }
        workflow?.GetType().GetMethod("SetNodeParam", [typeof(string), typeof(string), typeof(object)])
            ?.Invoke(workflow, [nodeId, key, value]);
    }

    private static IReadOnlyList<DynamicComboOption> DynamicComboOptions(PinDef pin)
    {
        if (pin.Metadata is null ||
            !pin.Metadata.TryGetValue("dynamic_combo_options", out var raw) ||
            raw is null)
            return [];

        if (raw is IReadOnlyList<DynamicComboOption> typed) return typed;

        var result = new List<DynamicComboOption>();
        if (raw is IEnumerable<Dictionary<string, object?>> dicts)
        {
            foreach (var d in dicts)
                if (TryReadOption(d, out var option)) result.Add(option);
            return result;
        }
        if (raw is IEnumerable<object?> objects)
        {
            foreach (var obj in objects)
            {
                if (obj is Dictionary<string, object?> d && TryReadOption(d, out var option))
                    result.Add(option);
                else if (obj is JsonElement je && TryReadOption(je, out var jsonOption))
                    result.Add(jsonOption);
            }
        }
        else if (raw is JsonElement je && je.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in je.EnumerateArray())
                if (TryReadOption(item, out var option)) result.Add(option);
        }
        return result;
    }

    private static IReadOnlyList<PinDef> DynamicComboInputs(PinDef pin, object? value)
        => ResolveDynamicComboOption(pin, value)?.Inputs ?? [];

    private static DynamicComboOption? ResolveDynamicComboOption(PinDef pin, object? value)
    {
        var options = DynamicComboOptions(pin);
        if (options.Count == 0) return null;
        var selected = value?.ToString();
        if (!string.IsNullOrEmpty(selected))
            for (var i = 0; i < options.Count; i++)
                if (options[i].Key == selected) return options[i];
        return options[0];
    }

    private static bool TryReadOption(Dictionary<string, object?> dict, out DynamicComboOption option)
    {
        var key = dict.TryGetValue("key", out var rawKey) ? rawKey?.ToString() ?? string.Empty : string.Empty;
        var inputs = ReadInputList(dict.TryGetValue("inputs", out var rawInputs) ? rawInputs : null);
        option = new DynamicComboOption(key, inputs);
        return !string.IsNullOrEmpty(key);
    }

    private static bool TryReadOption(JsonElement element, out DynamicComboOption option)
    {
        option = new DynamicComboOption(string.Empty, []);
        if (element.ValueKind != JsonValueKind.Object) return false;
        var key = element.TryGetProperty("key", out var keyElement) ? keyElement.ToString() : string.Empty;
        var inputs = element.TryGetProperty("inputs", out var inputsElement)
            ? ReadInputList(inputsElement)
            : [];
        option = new DynamicComboOption(key, inputs);
        return !string.IsNullOrEmpty(key);
    }

    private static IReadOnlyList<PinDef> ReadInputList(object? raw)
    {
        if (raw is null) return [];
        if (raw is IReadOnlyList<PinDef> typed) return typed;
        if (raw is ImmutableArray<PinDef> immutable) return immutable;
        var result = new List<PinDef>();
        if (raw is IEnumerable<PinDef> pins)
        {
            foreach (var pin in pins) result.Add(pin);
            return result;
        }
        if (raw is IEnumerable<object?> objects)
        {
            foreach (var obj in objects)
                if (obj is PinDef pin) result.Add(pin);
        }
        return result;
    }

    private static IReadOnlyList<PinDef> ReadInputList(JsonElement raw)
    {
        // JSON dynamic-combo metadata arrives before NodeInputDef conversion in
        // some partial-port paths. Building PinDef here would duplicate the
        // client parser, so keep JSON-only child inputs empty and let
        // TypeConversion own the true shape.
        _ = raw;
        return [];
    }

    public sealed record DynamicComboOption(string Key, IReadOnlyList<PinDef> Inputs);
}
