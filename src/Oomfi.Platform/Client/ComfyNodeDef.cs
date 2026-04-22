namespace Oomfi.Platform;

/// <summary>
/// A parsed node definition from ComfyUI's /object_info endpoint.
///
/// This is the raw server representation -- category, python_module, flags.
/// The graph layer converts this into its own NodeTypeDef for the editor.
/// Port of <c>client/comfy_node_def.py:ComfyNodeDef</c>.
/// </summary>
public sealed class ComfyNodeDef
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string PythonModule { get; set; } = "";
    /// <summary>Ordered list preserving input_order from the server.</summary>
    public List<NodeInputDef> Inputs { get; set; } = new();
    // Parallel lists (type name, display name, is_list flag).
    public List<string> Output { get; set; } = new();
    public List<string> OutputName { get; set; } = new();
    public List<bool> OutputIsList { get; set; } = new();
    public bool OutputNode { get; set; }
    public bool Deprecated { get; set; }
    public bool Experimental { get; set; }

    public IEnumerable<NodeInputDef> RequiredInputs => Inputs.Where(i => i.Required);
    public IEnumerable<NodeInputDef> OptionalInputs => Inputs.Where(i => !i.Required);

    /// <summary>
    /// Parse a single node entry from the /object_info response.
    /// Port of <c>client/comfy_node_def.py:parse_node_def</c>.
    /// </summary>
    public static ComfyNodeDef ParseNodeDef(string name, IReadOnlyDictionary<string, object?> raw)
    {
        var inp = raw.TryGetValue("input", out var i) && i is IReadOnlyDictionary<string, object?> id
            ? id : new Dictionary<string, object?>();
        var req = inp.TryGetValue("required", out var r) && r is IReadOnlyDictionary<string, object?> rd
            ? rd : new Dictionary<string, object?>();
        var opt = inp.TryGetValue("optional", out var o) && o is IReadOnlyDictionary<string, object?> od
            ? od : new Dictionary<string, object?>();

        // Respect input_order if provided, else dict order.
        var order = raw.TryGetValue("input_order", out var ord)
            && ord is IReadOnlyDictionary<string, object?> orderDict
                ? orderDict : new Dictionary<string, object?>();
        var reqOrder = order.TryGetValue("required", out var ro) && ro is IEnumerable<object?> roe
            ? roe.OfType<string>().ToList() : req.Keys.ToList();
        var optOrder = order.TryGetValue("optional", out var oo) && oo is IEnumerable<object?> ooe
            ? ooe.OfType<string>().ToList() : opt.Keys.ToList();

        var inputs = new List<NodeInputDef>();
        foreach (var k in reqOrder)
            if (req.TryGetValue(k, out var specObj) && specObj is IReadOnlyList<object?> spec)
                inputs.Add(NodeInputParsing.ParseInputSpec(k, spec, required: true));
        foreach (var k in optOrder)
            if (opt.TryGetValue(k, out var specObj) && specObj is IReadOnlyList<object?> spec)
                inputs.Add(NodeInputParsing.ParseInputSpec(k, spec, required: false));

        T Get<T>(string key, T fallback)
            => raw.TryGetValue(key, out var v) && v is T tv ? tv : fallback;

        return new ComfyNodeDef
        {
            Name = name,
            DisplayName = Get("display_name", name),
            Description = Get("description", ""),
            Category = Get("category", ""),
            PythonModule = Get("python_module", ""),
            Inputs = inputs,
            Output = raw.TryGetValue("output", out var op) && op is IEnumerable<object?> ope
                ? ope.OfType<string>().ToList() : new(),
            OutputName = raw.TryGetValue("output_name", out var onm) && onm is IEnumerable<object?> one
                ? one.OfType<string>().ToList() : new(),
            OutputIsList = raw.TryGetValue("output_is_list", out var oil) && oil is IEnumerable<object?> oile
                ? oile.OfType<bool>().ToList() : new(),
            OutputNode = Get("output_node", false),
            Deprecated = Get("deprecated", false),
            Experimental = Get("experimental", false),
        };
    }
}
