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

    public void GuiParamLabel(object pin, bool inline = false)
    {
        if (pin is not PinDef p) return;
        if (inline) ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(p.Name);
        if (!string.IsNullOrEmpty(p.Tooltip) && ImGui.IsItemHovered())
            ImGui.SetTooltip(p.Tooltip);
    }

    public void GuiParamControl(object workflow, string nodeId, object pin, Dictionary<string, object?> parameters)
    {
        if (pin is not PinDef p) return;

        parameters.TryGetValue(p.Name, out var value);
        value ??= p.Default;

        try
        {
            if (p.VirtualWidget)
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
            else if (HasDynamicComboOptions(p))
            {
                ComfyDynamicComboRender.GuiDynamicCombo(workflow, nodeId, p, parameters);
            }
            else if (p.Options is not null)
            {
                GuiCombo(workflow, nodeId, p.Name, value, p.Options, parameters);
            }
            else if (p.TypeName == "STRING")
            {
                GuiString(workflow, nodeId, p.Name, value, p, parameters);
            }
            else if (p.TypeName == "FLOAT")
            {
                GuiFloat(workflow, nodeId, p.Name, value, p, parameters);
            }
            else if (p.TypeName == "INT")
            {
                GuiInt(workflow, nodeId, p.Name, value, p, parameters);
            }
            else if (p.TypeName == "BOOLEAN")
            {
                GuiBool(workflow, nodeId, p.Name, value, parameters);
            }
            else
            {
                ImGui.TextDisabled(value?.ToString() ?? string.Empty);
            }
        }
        catch (Exception exc)
        {
            trace.TraceErr("params.widget.failed", $"node={nodeId} pin={p.Name} type={p.TypeName} error={exc.GetType().Name}");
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

    private string MultilineEditorKey(object workflow, string nodeId, string key)
    {
        var workflowScope = WorkflowScopeFn() ?? $"wf:{workflow.GetHashCode():x}";
        return $"{SurfaceId}:{workflowScope}:{nodeId}:{key}";
    }

    private string SyncMultilineEditor(object workflow, string nodeId, string key, string value)
    {
        var editorKey = MultilineEditorKey(workflow, nodeId, key);
        seenEditorKeys.Add(editorKey);
        if (!multilineEditors.TryGetValue(editorKey, out var text))
        {
            multilineEditors[editorKey] = value;
            return value;
        }
        return text;
    }

    private static void GuiCombo(
        object workflow,
        string nodeId,
        string key,
        object? value,
        IReadOnlyList<string> options,
        Dictionary<string, object?> parameters)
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
                    CommitParam(workflow, nodeId, key, option, parameters);
                if (selected) ImGui.SetItemDefaultFocus();
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private void GuiString(
        object workflow,
        string nodeId,
        string key,
        object? value,
        PinDef pin,
        Dictionary<string, object?> parameters)
    {
        var text = value?.ToString() ?? string.Empty;
        if (pin.Multiline)
        {
            text = SyncMultilineEditor(workflow, nodeId, key, text);
            if (ImGui.InputTextMultiline(
                    "##val",
                    ref text,
                    4096,
                    new Vec2(MathF.Max(1.0f, ImGui.GetContentRegionAvail().X), OwnedMultilineH)))
            {
                multilineEditors[MultilineEditorKey(workflow, nodeId, key)] = text;
                CommitParam(workflow, nodeId, key, text, parameters);
            }
            return;
        }

        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.InputText("##val", ref text, 2048))
            CommitParam(workflow, nodeId, key, text, parameters);
    }

    private static void GuiFloat(
        object workflow,
        string nodeId,
        string key,
        object? value,
        PinDef pin,
        Dictionary<string, object?> parameters)
    {
        var f = ComfyWidgets.CoerceFloat(value);
        var lo = pin.MinValue ?? 0.0f;
        var hi = pin.MaxValue ?? 1.0f;
        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.SliderFloat("##val", ref f, lo, hi))
            CommitParam(workflow, nodeId, key, f, parameters);
    }

    private static void GuiInt(
        object workflow,
        string nodeId,
        string key,
        object? value,
        PinDef pin,
        Dictionary<string, object?> parameters)
    {
        var i = CoerceLong(value);
        if (OverflowsInt32Widget(key, i, pin))
        {
            var text = i.ToString();
            ImGui.SetNextItemWidth(key.Contains("seed", StringComparison.OrdinalIgnoreCase) ? -60.0f : -1.0f);
            if (ImGui.InputText("##val", ref text, 256) &&
                long.TryParse(text, out var parsed))
                CommitParam(workflow, nodeId, key, parsed, parameters);

            if (key.Contains("seed", StringComparison.OrdinalIgnoreCase))
            {
                var seedLo = CoerceLong(pin.MinValue ?? 0.0f);
                var seedHi = CoerceLong(pin.MaxValue ?? Math.Max(seedLo, Int32Max));
                if (seedHi < seedLo) seedHi = Math.Max(seedLo, Int32Max);
                ImGui.SameLine();
                if (ImGui.Button("Rand##seed"))
                    CommitParam(workflow, nodeId, key, Random.Shared.NextInt64(seedLo, seedHi + 1), parameters);
            }
            return;
        }

        var intValue = (int)i;
        var lo = (int)(pin.MinValue ?? 0.0f);
        var hi = (int)(pin.MaxValue ?? 100.0f);
        ImGui.SetNextItemWidth(-1.0f);
        if (ImGui.SliderInt("##val", ref intValue, lo, hi))
            CommitParam(workflow, nodeId, key, intValue, parameters);
    }

    private static void GuiBool(
        object workflow,
        string nodeId,
        string key,
        object? value,
        Dictionary<string, object?> parameters)
    {
        var b = value is bool bb && bb;
        if (ImGui.Checkbox("##val", ref b))
            CommitParam(workflow, nodeId, key, b, parameters);
    }

    private static void CommitParam(
        object workflow,
        string nodeId,
        string key,
        object? value,
        Dictionary<string, object?> parameters)
    {
        parameters[key] = value;
        if (workflow is INodeGraph graph)
        {
            graph.SetNodeParam(nodeId, key, value);
            return;
        }
        workflow.GetType().GetMethod("SetNodeParam", [typeof(string), typeof(string), typeof(object)])
            ?.Invoke(workflow, [nodeId, key, value]);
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
    public static bool IsEditable(object pin)
    {
        if (pin is not PinDef p) return false;
        if (p.Direction != PinDirection.Input) return false;
        if (p.Options is not null) return true;
        if (p.TypeName is "FLOAT" or "INT" or "STRING" or "BOOLEAN") return true;
        if (ConnectionOnlyTypes.Contains(p.TypeName)) return false;
        return true;
    }

    /// <summary>Heuristic: does this pin hold a model-like value (checkpoint, lora, ...)?</summary>
    public static bool LooksLikeModelParam(object pin)
    {
        if (pin is not PinDef p) return false;
        if (p.Options is not null)
        {
            var limit = Math.Min(8, p.Options.Count);
            for (var i = 0; i < limit; i++)
            {
                var item = p.Options[i].ToLowerInvariant();
                if (item.Contains(".ckpt", StringComparison.Ordinal) ||
                    item.Contains(".pt", StringComparison.Ordinal) ||
                    item.Contains(".pth", StringComparison.Ordinal) ||
                    item.Contains(".bin", StringComparison.Ordinal) ||
                    item.Contains(".safetensors", StringComparison.Ordinal) ||
                    item.Contains(".gguf", StringComparison.Ordinal))
                    return true;
            }
        }

        var pinName = p.Name.ToLowerInvariant();
        var typeName = p.TypeName.ToLowerInvariant();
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
}
