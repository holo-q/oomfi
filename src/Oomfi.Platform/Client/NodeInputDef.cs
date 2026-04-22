namespace Oomfi.Platform;

/// <summary>
/// A single parsed input definition from a ComfyUI node.
///
/// Covers all input flavors:
/// <list type="bullet">
///   <item>Connection type:  Type='MODEL',    Combo=null, Constraints={}</item>
///   <item>Typed widget:     Type='INT',      Combo=null, Constraints={default,min,max}</item>
///   <item>Combo/enum:       Type='COMBO',    Combo=['euler',...], Constraints={}</item>
///   <item>Boolean:          Type='BOOLEAN',  Combo=null, Constraints={default}</item>
///   <item>String:           Type='STRING',   Combo=null, Constraints={default,multiline}</item>
/// </list>
/// Port of <c>client/node_input_def.py:NodeInputDef</c>.
/// </summary>
public sealed class NodeInputDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Required { get; set; } = true;
    public List<string>? Combo { get; set; }
    public Dictionary<string, object?> Constraints { get; set; } = new();

    /// <summary>Shorthand for <c>Constraints['default']</c>, or null.</summary>
    public object? Default => Constraints.TryGetValue("default", out var v) ? v : null;

    /// <summary>Normalized option defs for dynamic combos like COMFY_DYNAMICCOMBO_V3.</summary>
    public ImmutableArray<DynamicComboOptionDef> DynamicComboOptions =>
        NodeInputParsing.ParseDynamicComboOptions(Constraints);

    /// <summary>True if this input is a slot connection (not a widget).</summary>
    public bool IsConnection =>
        Combo is null
        && Constraints.Count == 0
        && Type != "INT" && Type != "FLOAT" && Type != "STRING" && Type != "BOOLEAN";
}

/// <summary>
/// One selectable branch inside a dynamic combo input definition.
///
/// Some custom nodes expose a primary combo whose selected option declares
/// further required widget inputs. The raw /object_info shape carries those
/// child inputs inline under each option entry. Normalizing that once lets the
/// graph and GUI layers reason about the active branch without re-parsing raw
/// dict blobs in every callsite.
/// Port of <c>client/node_input_def.py:DynamicComboOptionDef</c>.
/// </summary>
public sealed record DynamicComboOptionDef(string Key, ImmutableArray<NodeInputDef> Inputs)
{
    public DynamicComboOptionDef(string key) : this(key, ImmutableArray<NodeInputDef>.Empty) { }
}

/// <summary>
/// Free functions that operate on node input specs.
/// Python kept them as module-level helpers alongside NodeInputDef; C# needs
/// a host type, so they live here as the input-parsing namespace surface.
/// </summary>
public static class NodeInputParsing
{
    /// <summary>
    /// Parse a single input spec from /object_info into a NodeInputDef.
    ///
    /// Spec shapes:
    /// <list type="bullet">
    ///   <item>["MODEL"]                         connection type</item>
    ///   <item>["INT", {"default":0,"min":0}]    typed widget with constraints</item>
    ///   <item>[["euler","heun",...], {}]        combo/enum</item>
    /// </list>
    /// Port of <c>client/node_input_def.py:_parse_input_spec</c>.
    /// </summary>
    public static NodeInputDef ParseInputSpec(string name, IReadOnlyList<object?> spec, bool required)
    {
        var first = spec.Count > 0 ? spec[0] : null;
        var metaObj = spec.Count > 1 ? spec[1] : null;
        var meta = metaObj as IReadOnlyDictionary<string, object?>;
        var constraints = meta is null
            ? new Dictionary<string, object?>()
            : new Dictionary<string, object?>(meta);

        // Combo: first element is a list of string options (strings are
        // themselves IEnumerable<char>, so guard against matching a bare
        // string as a list).
        if (first is not string && first is IEnumerable<object?> firstList)
        {
            var combo = firstList.OfType<string>().ToList();
            return new NodeInputDef
            {
                Name = name,
                Type = "COMBO",
                Required = required,
                Combo = combo,
                Constraints = constraints,
            };
        }

        // Typed or connection: first element is a type string.
        return new NodeInputDef
        {
            Name = name,
            Type = first as string ?? "",
            Required = required,
            Constraints = constraints,
        };
    }

    /// <summary>
    /// Parse nested option-&gt;input branches from dynamic combo constraints.
    /// Port of <c>client/node_input_def.py:parse_dynamic_combo_options</c>.
    /// </summary>
    public static ImmutableArray<DynamicComboOptionDef> ParseDynamicComboOptions(
        IReadOnlyDictionary<string, object?>? constraints)
    {
        if (constraints is null) return ImmutableArray<DynamicComboOptionDef>.Empty;
        if (!constraints.TryGetValue("options", out var rawOptions)
            || rawOptions is not IEnumerable<object?> optList) return ImmutableArray<DynamicComboOptionDef>.Empty;

        var parsed = ImmutableArray.CreateBuilder<DynamicComboOptionDef>();
        foreach (var rawOption in optList)
        {
            if (rawOption is not IReadOnlyDictionary<string, object?> opt) continue;
            if (!opt.TryGetValue("key", out var keyVal) || keyVal is not string key || string.IsNullOrEmpty(key))
                continue;

            if (!opt.TryGetValue("inputs", out var rawInputsObj)
                || rawInputsObj is not IReadOnlyDictionary<string, object?> rawInputs)
            {
                parsed.Add(new DynamicComboOptionDef(key));
                continue;
            }

            var order = opt.TryGetValue("input_order", out var orderObj)
                && orderObj is IReadOnlyDictionary<string, object?> od ? od
                : (rawInputs.TryGetValue("input_order", out var mo)
                    && mo is IReadOnlyDictionary<string, object?> mod ? mod
                    : new Dictionary<string, object?>());

            var optionInputs = new List<NodeInputDef>();
            foreach (var (bucketName, req) in new[] { ("required", true), ("optional", false) })
            {
                if (!rawInputs.TryGetValue(bucketName, out var bucketObj)
                    || bucketObj is not IReadOnlyDictionary<string, object?> bucket) continue;

                IEnumerable<string> names;
                if (order.TryGetValue(bucketName, out var namesObj)
                    && namesObj is IEnumerable<object?> ne)
                {
                    names = ne.OfType<string>();
                }
                else
                {
                    names = bucket.Keys;
                }

                foreach (var iname in names)
                {
                    if (!bucket.TryGetValue(iname, out var specObj)
                        || specObj is not IReadOnlyList<object?> spec) continue;
                    optionInputs.Add(ParseInputSpec(iname, spec, req));
                }
            }

            parsed.Add(new DynamicComboOptionDef(key, optionInputs.ToImmutableArray()));
        }

        return parsed.ToImmutable();
    }

    /// <summary>
    /// Return the matching dynamic option, defaulting to the first entry.
    /// Port of <c>client/node_input_def.py:get_dynamic_combo_option</c>.
    /// </summary>
    public static DynamicComboOptionDef? GetDynamicComboOption(
        ImmutableArray<DynamicComboOptionDef> options, object? value)
    {
        if (options.IsDefaultOrEmpty) return null;
        if (value is string key)
        {
            foreach (var opt in options)
                if (opt.Key == key) return opt;
        }
        return options[0];
    }

    /// <summary>
    /// Return the effective widget default, including combo-first defaults.
    /// Port of <c>client/node_input_def.py:get_resolved_input_default</c>.
    /// </summary>
    public static object? GetResolvedInputDefault(NodeInputDef inp)
    {
        if (inp.Default is not null) return inp.Default;
        if (inp.Combo is { Count: > 0 }) return inp.Combo[0];
        var dyn = inp.DynamicComboOptions;
        if (!dyn.IsDefaultOrEmpty) return dyn[0].Key;
        return null;
    }
}
