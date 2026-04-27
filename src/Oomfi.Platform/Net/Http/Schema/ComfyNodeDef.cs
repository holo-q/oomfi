namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// A parsed node definition from ComfyUI's /object_info endpoint.
///
/// This is the raw server representation -- category, python_module, flags.
/// The graph layer converts this into its own NodeDef for the editor.
/// Port of <c>client/comfy_node_def.py:ComfyNodeDef</c>.
/// </summary>
public sealed record ComfyNodeDef
{
    public string Name         { get; init; } = "";
    public string DisplayName  { get; init; } = "";
    public string Description  { get; init; } = "";
    public string Category     { get; init; } = "";
    public string PythonModule { get; init; } = "";

    /// <summary>Ordered list preserving input_order from the server.</summary>
    public IReadOnlyList<NodeInputDef> Inputs { get; init; } = [];

    // Parallel lists (type name, display name, is_list flag).
    public IReadOnlyList<string> Output       { get; init; } = [];
    public IReadOnlyList<string> OutputName   { get; init; } = [];
    public IReadOnlyList<bool>   OutputIsList { get; init; } = [];
    public bool                  OutputNode   { get; init; }
    public bool                  Deprecated   { get; init; }
    public bool                  Experimental { get; init; }

    public IEnumerable<NodeInputDef> RequiredInputs => Inputs.Where(i => i.Required);
    public IEnumerable<NodeInputDef> OptionalInputs => Inputs.Where(i => !i.Required);

    /// <summary>
    /// Parse a single node entry from the /object_info response.
    /// Port of <c>client/comfy_node_def.py:parse_node_def</c>.
    /// </summary>
    public static ComfyNodeDef ParseNodeDef(string name, JsonElement raw)
    {
        JsonElement inp   = GetObject(raw, "input");
        JsonElement req   = GetObject(inp, "required");
        JsonElement opt   = GetObject(inp, "optional");
        JsonElement order = GetObject(raw, "input_order");

        // Respect input_order if provided, else JSON object order. ComfyUI uses
        // this order as part of the wire contract for widget values.
        List<string> reqOrder             = GetStringArray(order, "required");
        if (reqOrder.Count == 0) reqOrder = GetPropertyNames(req);
        List<string> optOrder             = GetStringArray(order, "optional");
        if (optOrder.Count == 0) optOrder = GetPropertyNames(opt);

        List<NodeInputDef> inputs = new();
        foreach (string k in reqOrder)
            if (TryGetProperty(req, k, out JsonElement spec) && spec.ValueKind == JsonValueKind.Array)
                inputs.Add(NodeInputParsing.ParseInputSpec(k, ToObjectList(spec), true));
        foreach (string k in optOrder)
            if (TryGetProperty(opt, k, out JsonElement spec) && spec.ValueKind == JsonValueKind.Array)
                inputs.Add(NodeInputParsing.ParseInputSpec(k, ToObjectList(spec), false));

        return new ComfyNodeDef
        {
            Name         = name,
            DisplayName  = GetString(raw, "display_name", name),
            Description  = GetString(raw, "description", ""),
            Category     = GetString(raw, "category", ""),
            PythonModule = GetString(raw, "python_module", ""),
            Inputs       = inputs,
            Output       = GetStringArray(raw, "output"),
            OutputName   = GetStringArray(raw, "output_name"),
            OutputIsList = GetBoolArray(raw, "output_is_list"),
            OutputNode   = GetBool(raw, "output_node", false),
            Deprecated   = GetBool(raw, "deprecated", false),
            Experimental = GetBool(raw, "experimental", false)
        };
    }

    private static JsonElement GetObject(JsonElement raw, string key)
    {
        return raw.ValueKind == JsonValueKind.Object
               && raw.TryGetProperty(key, out JsonElement value)
               && value.ValueKind == JsonValueKind.Object
            ? value
            : default;
    }

    private static bool TryGetProperty(JsonElement raw, string key, out JsonElement value)
    {
        if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty(key, out value))
            return true;
        value = default;
        return false;
    }

    private static string GetString(JsonElement raw, string key, string fallback)
    {
        return TryGetProperty(raw, key, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;
    }

    private static bool GetBool(JsonElement raw, string key, bool fallback)
    {
        if (!TryGetProperty(raw, key, out JsonElement value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True  => true,
            JsonValueKind.False => false,
            var _               => fallback
        };
    }

    private static List<string> GetStringArray(JsonElement raw, string key)
    {
        if (!TryGetProperty(raw, key, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            return [];
        List<string> result = new();
        foreach (JsonElement item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                result.Add(s);
        return result;
    }

    private static List<bool> GetBoolArray(JsonElement raw, string key)
    {
        if (!TryGetProperty(raw, key, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
            return [];
        List<bool> result = new();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.True) result.Add(true);
            else if (item.ValueKind == JsonValueKind.False) result.Add(false);
        }
        return result;
    }

    private static List<string> GetPropertyNames(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object) return [];
        return raw.EnumerateObject().Select(prop => prop.Name).ToList();
    }

    private static List<object?> ToObjectList(JsonElement raw)
    {
        List<object?> result = new();
        foreach (JsonElement item in raw.EnumerateArray())
            result.Add(JsonElementToObject(item));
        return result;
    }

    private static object? JsonElementToObject(JsonElement raw) => raw.ValueKind switch
    {
        JsonValueKind.Object => raw.EnumerateObject()
            .ToDictionary(prop => prop.Name, prop => JsonElementToObject(prop.Value)),
        JsonValueKind.Array  => raw.EnumerateArray().Select(JsonElementToObject).ToList(),
        JsonValueKind.String => raw.GetString(),
        JsonValueKind.Number => raw.TryGetInt64(out long i) ? i : raw.GetDouble(),
        JsonValueKind.True   => true,
        JsonValueKind.False  => false,
        var _                => null
    };
}
