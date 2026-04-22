namespace Oomfi.Platform;

/// <summary>
/// Parameter widget surface shared by Drawer and Properties.
///
/// Owns multiline editor state (cursor, selection, undo) per-surface so two
/// surfaces rendering the same node don't collide on editor identity. The
/// dispatch vocabulary maps ComfyUI pin types to imgui controls through
/// <see cref="ComfyPinControls"/>.
///
/// Per-frame protocol:
///   1. <see cref="BeginFrame"/> — clears pending-commit state, marks live.
///   2. Calls into <see cref="GuiParamLabel"/> / <see cref="GuiParamControl"/>.
///   3. <see cref="EndFrame"/> — drains pending undo/assignments, ticks dirty flags.
///
/// </summary>
public class ComfyParamSurface
{
    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.comfy.params");
    private const float OwnedMultilineH = 120.0f;
    private const long Int32Min = int.MinValue;
    private const long Int32Max = int.MaxValue;

    private readonly Dictionary<string, string> multilineEditors = new(StringComparer.Ordinal);
    private readonly HashSet<string> seenEditorKeys = new(StringComparer.Ordinal);

    public string SurfaceId { get; }
    public Func<string?> WorkflowScopeFn { get; }

    public ComfyParamSurface(string surfaceId, Func<string?> workflowScopeFn)
    {
        SurfaceId = surfaceId;
        WorkflowScopeFn = workflowScopeFn;
    }

    public void BeginFrame() => seenEditorKeys.Clear();

    public void EndFrame()
    {
        var stale = new List<string>();
        foreach (var key in multilineEditors.Keys)
            if (!seenEditorKeys.Contains(key))
                stale.Add(key);
        for (var i = 0; i < stale.Count; i++)
            multilineEditors.Remove(stale[i]);
    }

    public void GuiParamLabel(PinDef pin, bool inline = false)
    {
        if (inline) ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(pin.Name);
        if (!string.IsNullOrEmpty(pin.Tooltip) && ImGui.IsItemHovered())
            ImGui.SetTooltip(pin.Tooltip);
    }

    public void GuiParamControl(ParamEditContext ctx, PinDef pin)
    {
        var value = ParamToObject(ctx.Parameters, pin.Name) ?? pin.Default;

        try
        {
            if (pin.VirtualWidget)
            {
                ImGui.BeginDisabled();
                try
                {
                    ImGui.TextWrapped(value is not null && value.ToString()?.Length > 0
                        ? value.ToString()
                        : "(empty)");
                }
                finally
                {
                    ImGui.EndDisabled();
                }
            }
            else if (HasDynamicComboOptions(pin))
            {
                ComfyDynamicComboRender.GuiDynamicCombo(ctx, pin);
            }
            else if (pin.Options is not null)
            {
                GuiCombo(ctx, pin.Name, value, pin.Options);
            }
            else if (pin.TypeName == "STRING")
            {
                GuiString(ctx, pin.Name, value, pin);
            }
            else if (pin.TypeName == "FLOAT")
            {
                GuiFloat(ctx, pin.Name, value, pin);
            }
            else if (pin.TypeName == "INT")
            {
                GuiInt(ctx, pin.Name, value, pin);
            }
            else if (pin.TypeName == "BOOLEAN")
            {
                GuiBool(ctx, pin.Name, value);
            }
            else
            {
                ImGui.TextDisabled(value?.ToString() ?? string.Empty);
            }
        }
        catch (Exception exc)
        {
            trace.TraceErr("params.widget.failed", $"node={ctx.NodeId} pin={pin.Name} type={pin.TypeName} error={exc.GetType().Name}");
            ImGui.BeginDisabled();
            try
            {
                ImGui.TextWrapped(value is not null && value.ToString()?.Length > 0
                    ? value.ToString()
                    : "(widget error)");
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
    }

    private string MultilineEditorKey(ParamEditContext ctx, string key)
    {
        var workflowScope = WorkflowScopeFn() ?? $"host:{ctx.Host.GetHashCode():x}";
        return $"{SurfaceId}:{workflowScope}:{ctx.NodeId}:{key}";
    }

    private string SyncMultilineEditor(ParamEditContext ctx, string key, string value)
    {
        var editorKey = MultilineEditorKey(ctx, key);
        seenEditorKeys.Add(editorKey);
        if (!multilineEditors.TryGetValue(editorKey, out var text))
        {
            multilineEditors[editorKey] = value;
            return value;
        }
        return text;
    }

    private static void GuiCombo(
        ParamEditContext ctx,
        string key,
        object? value,
        IReadOnlyList<string> options)
    {
        if (options.Count == 0) return;
        var current = value?.ToString() ?? string.Empty;
        var preview = current.Length == 0 ? options[0] : current;
        ImGui.SetNextItemWidth(-1.0f);
        if (!ImGui.BeginCombo("##val", preview)) return;
        try
        {
            for (var i = 0; i < options.Count; i++)
            {
                var option = options[i];
                var selected = option == preview;
                if (ImGui.Selectable(option, selected))
                    CommitParam(ctx, key, option);
                if (selected) ImGui.SetItemDefaultFocus();
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private void GuiString(
        ParamEditContext ctx,
        string key,
        object? value,
        PinDef pin)
    {
        var text = value?.ToString() ?? string.Empty;
        if (pin.Multiline)
        {
            text = SyncMultilineEditor(ctx, key, text);
            if (ImGui.InputTextMultiline(
                    "##val",
                    ref text,
                    4096,
                    new Vec2(MathF.Max(1.0f, ImGui.GetContentRegionAvail().X), OwnedMultilineH)))
            {
                multilineEditors[MultilineEditorKey(ctx, key)] = text;
                CommitParam(ctx, key, text);
            }
            return;
        }

        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.InputText("##val", ref text, 2048))
            CommitParam(ctx, key, text);
    }

    private static void GuiFloat(
        ParamEditContext ctx,
        string key,
        object? value,
        PinDef pin)
    {
        var f = ComfyWidgets.CoerceFloat(value);
        var lo = pin.MinValue ?? 0.0f;
        var hi = pin.MaxValue ?? 1.0f;
        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.SliderFloat("##val", ref f, lo, hi))
            CommitParam(ctx, key, f);
    }

    private static void GuiInt(
        ParamEditContext ctx,
        string key,
        object? value,
        PinDef pin)
    {
        var i = CoerceLong(value);
        if (OverflowsInt32Widget(key, i, pin))
        {
            var text = i.ToString();
            ImGui.SetNextItemWidth(key.Contains("seed", StringComparison.OrdinalIgnoreCase) ? -60.0f : -1.0f);
            if (ImGui.InputText("##val", ref text, 256) &&
                long.TryParse(text, out var parsed))
                CommitParam(ctx, key, parsed);

            if (key.Contains("seed", StringComparison.OrdinalIgnoreCase))
            {
                var seedLo = CoerceLong(pin.MinValue ?? 0.0f);
                var seedHi = CoerceLong(pin.MaxValue ?? Math.Max(seedLo, Int32Max));
                if (seedHi < seedLo) seedHi = Math.Max(seedLo, Int32Max);
                ImGui.SameLine();
                if (ImGui.Button("Rand##seed"))
                    CommitParam(ctx, key, Random.Shared.NextInt64(seedLo, seedHi + 1));
            }
            return;
        }

        var intValue = (int)i;
        var lo = (int)(pin.MinValue ?? 0.0f);
        var hi = (int)(pin.MaxValue ?? 100.0f);
        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.SliderInt("##val", ref intValue, lo, hi))
            CommitParam(ctx, key, intValue);
    }

    private static void GuiBool(
        ParamEditContext ctx,
        string key,
        object? value)
    {
        var b = value is bool bb && bb;
        if (ImGui.Checkbox("##val", ref b))
            CommitParam(ctx, key, b);
    }

    private static void CommitParam(ParamEditContext ctx, string key, object? value)
    {
        ctx.Host.SetNodeParam(ctx.NodeId, key, ComfyParamSurfaceHelpers.ToComfyValue(value));
        trace.TraceEvent("params.commit", $"node={ctx.NodeId} key={key} value={value?.GetType().Name ?? "null"}");
    }

    internal static object? ParamToObject(IReadOnlyDictionary<string, ComfyValue?> parameters, string key)
    {
        return parameters.TryGetValue(key, out var value)
            ? ComfyParamSurfaceHelpers.ToObject(value)
            : null;
    }

    private static bool HasDynamicComboOptions(PinDef pin)
    {
        return pin.Metadata is not null &&
               pin.Metadata.TryGetValue("dynamic_combo_options", out var raw) &&
               raw is not null;
    }

    private static long CoerceLong(object? value)
    {
        return value switch
        {
            bool b => b ? 1 : 0,
            byte b => b,
            short s => s,
            int i => i,
            long l => l,
            float f => (long)f,
            double d => (long)d,
            string s => long.TryParse(s, out var parsed) ? parsed : 0,
            null => 0,
            _ => long.TryParse(value.ToString(), out var parsed) ? parsed : 0,
        };
    }

    private static bool OverflowsInt32Widget(string key, long value, PinDef pin)
    {
        if (key.Contains("seed", StringComparison.OrdinalIgnoreCase)) return true;
        if (value is < Int32Min or > Int32Max) return true;
        if (pin.MinValue is { } min && (min < Int32Min || min > Int32Max)) return true;
        if (pin.MaxValue is { } max && (max < Int32Min || max > Int32Max)) return true;
        return false;
    }
}

/// <summary>Back-compat alias — module name was <c>ParamSurface</c>.</summary>
public sealed class ParamSurface : ComfyParamSurface
{
    public ParamSurface(string surfaceId, Func<string?> workflowScopeFn)
        : base(surfaceId, workflowScopeFn) { }
}

public static class ComfyParamSurfaceHelpers
{
    private static readonly HashSet<string> ConnectionOnlyTypes = new(StringComparer.Ordinal)
    {
        "IMAGE", "LATENT", "MODEL", "CONDITIONING",
        "CLIP", "VAE", "CONTROL_NET", "MASK",
        "CLIP_VISION", "CLIP_VISION_OUTPUT", "STYLE_MODEL",
        "GLIGEN", "UPSCALE_MODEL", "SIGMAS", "NOISE",
        "SAMPLER", "GUIDER", "TAESD",
    };

    /// <summary>True if the pin is user-editable (vs connection-only types like IMAGE/MODEL).</summary>
    public static bool IsEditable(PinDef pin)
    {
        if (pin.Direction != PinDirection.Input) return false;
        if (pin.Options is not null) return true;
        if (pin.TypeName is "FLOAT" or "INT" or "STRING" or "BOOLEAN") return true;
        if (ConnectionOnlyTypes.Contains(pin.TypeName)) return false;
        return true;
    }

    /// <summary>Heuristic: does this pin hold a model-like value (checkpoint, lora, ...)?</summary>
    public static bool LooksLikeModelParam(PinDef pin)
    {
        if (pin.Options is not null)
        {
            var limit = Math.Min(8, pin.Options.Count);
            for (var i = 0; i < limit; i++)
            {
                var item = pin.Options[i].ToLowerInvariant();
                if (item.Contains(".ckpt", StringComparison.Ordinal) ||
                    item.Contains(".pt", StringComparison.Ordinal) ||
                    item.Contains(".pth", StringComparison.Ordinal) ||
                    item.Contains(".bin", StringComparison.Ordinal) ||
                    item.Contains(".safetensors", StringComparison.Ordinal) ||
                    item.Contains(".gguf", StringComparison.Ordinal))
                    return true;
            }
        }

        var pinName = pin.Name.ToLowerInvariant();
        var typeName = pin.TypeName.ToLowerInvariant();
        string[] nameTokens =
        [
            "model", "ckpt", "checkpoint", "lora", "vae", "control",
            "clip", "embedding", "upscale",
        ];
        for (var i = 0; i < nameTokens.Length; i++)
            if (pinName.Contains(nameTokens[i], StringComparison.Ordinal))
                return true;

        string[] typeTokens = ["model", "vae", "clip", "control"];
        for (var i = 0; i < typeTokens.Length; i++)
            if (typeName.Contains(typeTokens[i], StringComparison.Ordinal))
                return true;

        return false;
    }

    public static ParamEditContext CreateEditContext(
        INodeParamHost host,
        string nodeId,
        IReadOnlyDictionary<string, object?> parameters)
    {
        var typed = new Dictionary<string, ComfyValue?>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
            typed[key] = ToComfyValue(value);
        return new ParamEditContext(host, nodeId, typed);
    }

    public static ComfyValue? ToComfyValue(object? value)
    {
        return value switch
        {
            null => null,
            ComfyValue comfyValue => comfyValue,
            bool b => new ComfyValue.Bool(b),
            byte b => new ComfyValue.Number(b, true),
            short s => new ComfyValue.Number(s, true),
            int i => new ComfyValue.Number(i, true),
            long l => new ComfyValue.Number(l, true),
            float f => new ComfyValue.Number(f, false),
            double d => new ComfyValue.Number(d, false),
            decimal d => new ComfyValue.Number((double)d, false),
            string s => new ComfyValue.Text(s),
            JsonElement element => ComfyValue.FromElement(element),
            IReadOnlyList<object?> list => ToComfyArray(list),
            IReadOnlyDictionary<string, object?> dict => ToComfyObject(dict),
            _ => new ComfyValue.Text(value.ToString() ?? string.Empty),
        };
    }

    public static object? ToObject(ComfyValue? value)
    {
        return value switch
        {
            null => null,
            ComfyValue.Null => null,
            ComfyValue.Bool b => b.Value,
            ComfyValue.Number n when n.Integral => (long)n.Value,
            ComfyValue.Number n => n.Value,
            ComfyValue.Text t => t.Value,
            ComfyValue.Link l => new object?[] { l.SourceNodeId, l.OutputIndex },
            ComfyValue.Array a => a.Items.Select(ToObject).ToArray(),
            ComfyValue.Object o => o.Properties.ToDictionary(kv => kv.Key, kv => ToObject(kv.Value)),
            _ => null,
        };
    }

    private static ComfyValue.Array ToComfyArray(IReadOnlyList<object?> list)
    {
        var items = new List<ComfyValue>();
        for (var i = 0; i < list.Count; i++)
            items.Add(ToComfyValue(list[i]) ?? new ComfyValue.Null());
        return new ComfyValue.Array(items);
    }

    private static ComfyValue.Object ToComfyObject(IReadOnlyDictionary<string, object?> dict)
    {
        var props = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
        foreach (var (key, value) in dict)
            props[key] = ToComfyValue(value) ?? new ComfyValue.Null();
        return new ComfyValue.Object(props);
    }
}
