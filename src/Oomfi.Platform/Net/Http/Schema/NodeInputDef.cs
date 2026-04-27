using Oomfi.Platform.Graph;

namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// A single parsed input definition from ComfyUI /object_info. Constraints
/// stay in Oomfi's domain value algebra so client, graph, and render code
/// do not re-open JSON dictionaries at each boundary.
/// </summary>
public sealed class NodeInputDef
{
    public string                                  Name        { get; set; } = "";
    public string                                  Type        { get; set; } = "";
    public bool                                    Required    { get; set; } = true;
    // combo/constraints are pure storage — demoted to fields. NodeInputDef is
    // not registered on OomfiPlatformJson (it's internal-only, hydrated by
    // NodeInputParsing), so wire compat isn't at stake here; the rename only
    // affects the C# API surface.
    public List<string>?                           combo;
    public IReadOnlyDictionary<string, ComfyValue> constraints = new Dictionary<string, ComfyValue>();

    /// <summary>Shorthand for constraints["default"], or null.</summary>
    public ComfyValue? Default => constraints.TryGetValue("default", out ComfyValue? v) ? v : null;

    /// <summary>Normalized option defs for dynamic combos like COMFY_DYNAMICCOMBO_V3.</summary>
    public ImmutableArray<DynamicComboOptionDef> DynamicComboOptions =>
        NodeInputParsing.ParseDynamicComboOptions(constraints);

    /// <summary>True if this input is a slot connection (not a widget).</summary>
    public bool IsConnection =>
        combo is null
        && constraints.Count == 0
        && Type != "INT" && Type != "FLOAT" && Type != "STRING" && Type != "BOOLEAN";
}

/// <summary>Explicit ComfyUI tuple shape: [type, constraints?, meta?].</summary>
public sealed record InputSpecTuple(
    object? TypeSpec,
    IReadOnlyDictionary<string, ComfyValue> Constraints,
    IReadOnlyDictionary<string, ComfyValue> Meta)
{
    public static InputSpecTuple FromLegacySpec(IReadOnlyList<object?> spec)
    {
        object? first = spec.Count > 0 ? spec[0] : null;
        IReadOnlyDictionary<string, ComfyValue> constraints = spec.Count > 1
            ? NodeInputParsing.ToComfyDictionary(spec[1])
            : new Dictionary<string, ComfyValue>();
        IReadOnlyDictionary<string, ComfyValue> meta = spec.Count > 2
            ? NodeInputParsing.ToComfyDictionary(spec[2])
            : new Dictionary<string, ComfyValue>();
        return new InputSpecTuple(first, constraints, meta);
    }
}

/// <summary>One selectable branch inside a dynamic combo input definition.</summary>
public sealed record DynamicComboOptionDef(string Key, ImmutableArray<NodeInputDef> Inputs)
{
    public DynamicComboOptionDef(string key) : this(key, ImmutableArray<NodeInputDef>.Empty) { }
}

/// <summary>Typed parser helpers for ComfyUI object_info input specs.</summary>
public static class NodeInputParsing
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.comfy.nodeinput");

    public static NodeInputDef ParseInputSpec(string name, InputSpecTuple spec, bool required)
    {
        using IDisposable span = log.TraceSpan("nodeinput.parse");
        log.TraceEvent("nodeinput.parse.enter", $"name={name} required={required}");

        if (spec.TypeSpec is not string && spec.TypeSpec is IEnumerable<object?> firstList)
        {
            List<string> combo = firstList.OfType<string>().ToList();
            log.TraceEvent("nodeinput.parse.combo", $"name={name} options={combo.Count}");
            return new NodeInputDef
            {
                Name        = name,
                Type        = "COMBO",
                Required    = required,
                combo       = combo,
                constraints = spec.Constraints
            };
        }

        NodeInputDef result = new()
        {
            Name        = name,
            Type        = spec.TypeSpec as string ?? "",
            Required    = required,
            constraints = spec.Constraints
        };
        log.TraceEvent("nodeinput.parse.typed", $"name={name} type={result.Type} constraints={result.constraints.Count}");
        return result;
    }

    public static NodeInputDef ParseInputSpec(string name, IReadOnlyList<object?> spec, bool required) =>
        ParseInputSpec(name, InputSpecTuple.FromLegacySpec(spec), required);

    public static ImmutableArray<DynamicComboOptionDef> ParseDynamicComboOptions(
        IReadOnlyDictionary<string, ComfyValue>? constraints)
    {
        using IDisposable span = log.TraceSpan("nodeinput.dynamic_combo");
        if (constraints is null) return ImmutableArray<DynamicComboOptionDef>.Empty;
        if (!constraints.TryGetValue("options", out ComfyValue? rawOptions) || rawOptions is not ComfyValue.Array options)
            return ImmutableArray<DynamicComboOptionDef>.Empty;

        ImmutableArray<DynamicComboOptionDef>.Builder parsed = ImmutableArray.CreateBuilder<DynamicComboOptionDef>();
        for (int i = 0; i < options.Items.Count; i++)
        {
            if (options.Items[i] is not ComfyValue.Object opt) continue;
            if (!TryGetText(opt.Properties, "key", out string key) || string.IsNullOrEmpty(key))
                continue;

            if (!opt.Properties.TryGetValue("inputs", out ComfyValue? rawInputsObj) || rawInputsObj is not ComfyValue.Object rawInputs)
            {
                parsed.Add(new DynamicComboOptionDef(key));
                continue;
            }

            IReadOnlyDictionary<string, ComfyValue> order = new Dictionary<string, ComfyValue>();
            if (opt.Properties.TryGetValue("input_order", out ComfyValue? orderObj) && orderObj is ComfyValue.Object optionOrder)
                order = optionOrder.Properties;
            else if (rawInputs.Properties.TryGetValue("input_order", out ComfyValue? rawOrderObj) && rawOrderObj is ComfyValue.Object rawOrder)
                order = rawOrder.Properties;

            List<NodeInputDef> optionInputs = [];
            ParseDynamicBucket(rawInputs.Properties, order, "required", true, optionInputs);
            ParseDynamicBucket(rawInputs.Properties, order, "optional", false, optionInputs);
            parsed.Add(new DynamicComboOptionDef(key, [..optionInputs]));
        }

        log.TraceEvent("nodeinput.dynamic_combo.done", $"options={parsed.Count}");
        return parsed.ToImmutable();
    }

    public static DynamicComboOptionDef? GetDynamicComboOption(
        ImmutableArray<DynamicComboOptionDef> options,
        ComfyValue? value)
    {
        if (options.IsDefaultOrEmpty) return null;
        if (value is ComfyValue.Text key)
        {
            foreach (DynamicComboOptionDef opt in options)
                if (opt.Key == key.Value)
                    return opt;
        }
        return options[0];
    }

    public static ComfyValue? GetResolvedInputDefault(NodeInputDef inp)
    {
        if (inp.Default is not null) return inp.Default;
        if (inp.combo is { Count: > 0 }) return new ComfyValue.Text(inp.combo[0]);
        ImmutableArray<DynamicComboOptionDef> dyn = inp.DynamicComboOptions;
        if (!dyn.IsDefaultOrEmpty) return new ComfyValue.Text(dyn[0].Key);
        return null;
    }

    internal static IReadOnlyDictionary<string, ComfyValue> ToComfyDictionary(object? raw)
    {
        if (raw is IReadOnlyDictionary<string, ComfyValue> typed) return typed;
        if (raw is IReadOnlyDictionary<string, object?> legacy)
        {
            Dictionary<string, ComfyValue> result = new(StringComparer.Ordinal);
            foreach ((string key, object? value) in legacy)
                result[key] = WorkflowGraph.ToComfyValue(value);
            return result;
        }
        if (raw is ComfyValue.Object obj) return obj.Properties;
        return new Dictionary<string, ComfyValue>();
    }

    private static void ParseDynamicBucket(
        IReadOnlyDictionary<string, ComfyValue> rawInputs,
        IReadOnlyDictionary<string, ComfyValue> order,
        string bucketName,
        bool required,
        List<NodeInputDef> optionInputs)
    {
        if (!rawInputs.TryGetValue(bucketName, out ComfyValue? bucketObj) || bucketObj is not ComfyValue.Object bucket)
            return;

        IEnumerable<string> names = OrderedNames(bucket.Properties, order, bucketName);
        foreach (string name in names)
        {
            if (!bucket.Properties.TryGetValue(name, out ComfyValue? specObj) || specObj is not ComfyValue.Array spec)
                continue;
            optionInputs.Add(ParseInputSpec(name, ToInputSpecTuple(spec), required));
        }
    }

    private static IEnumerable<string> OrderedNames(
        IReadOnlyDictionary<string, ComfyValue> bucket,
        IReadOnlyDictionary<string, ComfyValue> order,
        string bucketName)
    {
        if (order.TryGetValue(bucketName, out ComfyValue? namesObj) && namesObj is ComfyValue.Array names)
        {
            foreach (ComfyValue name in names.Items)
                if (name is ComfyValue.Text text)
                    yield return text.Value;
            yield break;
        }

        foreach (string key in bucket.Keys)
            yield return key;
    }

    private static InputSpecTuple ToInputSpecTuple(ComfyValue.Array spec)
    {
        object? first = spec.Items.Count > 0 ? ToLegacyObject(spec.Items[0]) : null;
        IReadOnlyDictionary<string, ComfyValue> constraints = spec.Items.Count > 1 && spec.Items[1] is ComfyValue.Object c
            ? c.Properties
            : new Dictionary<string, ComfyValue>();
        IReadOnlyDictionary<string, ComfyValue> meta = spec.Items.Count > 2 && spec.Items[2] is ComfyValue.Object m
            ? m.Properties
            : new Dictionary<string, ComfyValue>();
        return new InputSpecTuple(first, constraints, meta);
    }

    private static object? ToLegacyObject(ComfyValue value) => value switch
    {
        ComfyValue.Text text   => text.Value,
        ComfyValue.Array array => array.Items.Select(ToLegacyObject).ToList(),
        var _                  => JsonHelpers.JsonNodeToLegacyObject(value.ToJson())
    };

    private static bool TryGetText(IReadOnlyDictionary<string, ComfyValue> props, string key, out string value)
    {
        if (props.TryGetValue(key, out ComfyValue? raw) && raw is ComfyValue.Text text)
        {
            value = text.Value;
            return true;
        }
        value = string.Empty;
        return false;
    }
}
