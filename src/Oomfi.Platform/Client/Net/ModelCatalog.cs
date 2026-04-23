namespace Oomfi.Platform;

/// <summary>
/// Model catalog actor -- owns the ComfyUI model surface vocabulary.
///
/// Extracted from OmfiServer where it lived as a fully formed actor with zero
/// shared state alongside connection lifecycle. The model catalog has its own
/// type family, its own callsite community (ModelBrowserWindow), and its own
/// fetch/assign verbs. Giving it a first-class home makes the authority map
/// truthful: OmfiServer owns transport + execution, ModelCatalog owns the
/// model index + assignment surface.
///
/// Lives in <c>Oomfi.Client.Net</c> (not <c>Oomfi.Client</c> root) because it
/// is an orchestrator with a Notifier and async fetch loop, not a transport
/// DTO. The root namespace stays focused on ComfyUI protocol types
/// (request/response records, queue items, execution errors); <c>Net</c>
/// holds the server-facing actors that coordinate those primitives.
///
/// Port of <c>net/model_catalog.py:ModelCatalog</c>.
/// </summary>
public sealed class ModelCatalog
{
    private static readonly TraceLogger _trace = TraceLogger.Get("comfy.model_catalog");

    // ── Section policy ────────────────────────────────────────────────────
    private static readonly ImmutableArray<ModelCatalogSection> _sections = ImmutableArray.Create(
        new ModelCatalogSection("checkpoints", "Checkpoints"),
        new ModelCatalogSection("loras", "LoRAs"),
        new ModelCatalogSection("vae", "VAEs"),
        new ModelCatalogSection("controlnet", "ControlNets"),
        new ModelCatalogSection("clip", "CLIP"),
        new ModelCatalogSection("clip_vision", "CLIP Vision"),
        new ModelCatalogSection("diffusion_models", "Diffusion"),
        new ModelCatalogSection("upscale_models", "Upscalers"),
        new ModelCatalogSection("embeddings", "Embeddings")
    );

    private readonly ComfyClient _client;
    private readonly INotifier?  _notifier;

    public ModelCatalog(ComfyClient client, INotifier? notifier)
    {
        _client   = client;
        _notifier = notifier;
    }

    public bool IsConnected => _client.IsConnected;

    /// <summary>
    /// Return the model catalog section policy.
    ///
    /// The model browser should not define what the ComfyUI-side model surface
    /// is. That vocabulary belongs with the catalog actor that fetches and
    /// refreshes it.
    /// </summary>
    public ImmutableArray<ModelCatalogSection> GetSections() => _sections;

    public string? GetPinFolderHint(PinDef pin)
        => PinAcceptsModel(pin) ? ModelPinFolderHint(pin) : null;

    // ── Pin heuristics ─────────────────────────────────────────────────────

    private static bool HasModelExtension(object? value)
    {
        if (value is not string s) return false;
        var lo = s.ToLowerInvariant();
        return lo.Contains(".ckpt") || lo.Contains(".pt") || lo.Contains(".pth")
               || lo.Contains(".bin") || lo.Contains(".safetensors") || lo.Contains(".gguf");
    }

    private static bool PinAcceptsModel(PinDef pin)
    {
        List<string>? options  = pin.Options;
        var           pinName  = pin.Name.ToLowerInvariant();
        var           typeName = pin.TypeName.ToLowerInvariant();
        if (options is not null && options.Take(8).Any(HasModelExtension)) return true;

        var nameTokens = new[] { "model", "ckpt", "checkpoint", "lora", "vae", "control", "clip", "embedding", "upscale" };
        if (nameTokens.Any(t => pinName.Contains(t))) return true;
        var typeTokens = new[] { "model", "vae", "clip", "control" };
        return typeTokens.Any(t => typeName.Contains(t));
    }

    private static string? ModelPinFolderHint(PinDef pin)
    {
        var lo = pin.Name.ToLowerInvariant();
        if (lo.Contains("ckpt") || lo.Contains("checkpoint")) return "checkpoints";
        if (lo.Contains("lora")) return "loras";
        if (lo.Contains("vae")) return "vae";
        if (lo.Contains("control")) return "controlnet";
        if (lo.Contains("clip_vision") || lo.Contains("clip vision")) return "clip_vision";
        if (lo.Contains("clip")) return "clip";
        if (lo.Contains("upscale")) return "upscale_models";
        if (lo.Contains("embed")) return "embeddings";
        if (lo.Contains("diffusion") || lo.Contains("unet")) return "diffusion_models";
        return null;
    }

    // ── Assignment surface ─────────────────────────────────────────────────

    public List<ModelAssignmentTarget> QueryTargets(
        WorkflowGraph workflow,
        string nodeId,
        Func<PinDef, bool> editable)
    {
        GraphNode? node = workflow.GetNodes().FirstOrDefault(n => n.id == nodeId);
        if (node is null) return new List<ModelAssignmentTarget>();
        NodeTypeDef? tdef = workflow.GetNodeType(node.typeId);
        if (tdef is null) return new List<ModelAssignmentTarget>();
        var                         label   = string.IsNullOrEmpty(tdef.Label) ? tdef.TypeId : tdef.Label;
        List<ModelAssignmentTarget> targets = new();
        foreach (PinDef pin in tdef.Inputs)
        {
            if (!editable(pin)) continue;
            var hint = GetPinFolderHint(pin);
            if (hint is null) continue;
            var val = (node.@params.TryGetValue(pin.Name, out NodeValue? pv) ? pv : pin.Default)?.ToString() ?? "";
            targets.Add(new ModelAssignmentTarget(
                node.id,
                label,
                pin.Name,
                val,
                hint));
        }
        return targets;
    }

    public void Assign(WorkflowGraph workflow, string nodeId, string pinName, string modelName)
    {
        workflow.SetNodeParam(nodeId, pinName, new ComfyValue.Text(modelName));
        _notifier?.Push($"Assigned {modelName} -> {pinName}", 2.5);
    }

    public void RequestCatalog(Action<IReadOnlyDictionary<string, List<string>>> onLoaded)
    {
        if (!_client.IsConnected)
        {
            _trace.TraceEvent("model_catalog.fetch.aborted", "reason=disconnected");
            onLoaded(new Dictionary<string, List<string>>());
            return;
        }
        _trace.TraceEvent("model_catalog.fetch.requested", _client.Address);

        ComfyClient client = _client;
        AsyncThread.Run(async () =>
        {
            Dictionary<string, List<string>> models = new();
            foreach (ModelCatalogSection section in _sections)
            {
                List<string> list = section.Name == "embeddings"
                    ? await client.GetEmbeddingsAsync()
                    : await client.GetModelsAsync(section.Name);
                list.Sort(StringComparer.Ordinal);
                models[section.Name] = list;
            }
            var optionCount = models.Values.Sum(l => l.Count);
            _trace.TraceEvent("model_catalog.fetch.loaded",
                $"sections={models.Count} options={optionCount}");
            onLoaded(models);
        });
    }
}
