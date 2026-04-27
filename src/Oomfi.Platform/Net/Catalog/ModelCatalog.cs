using Oomfi.Platform.Graph;
using Oomfi.Platform.Net.Client;

using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Net.Catalog;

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
    private static readonly TraceLogger _log = TraceLogger.Get("comfy.model_catalog");

    /// <summary>
    /// One section in the ComfyUI model catalog (checkpoints, loras, vae, ...).
    /// Port of <c>client/model_catalog_section.py:ModelCatalogSection</c>.
    /// </summary>
    public sealed record Section(string Name, string Label);

    // ── Section policy ────────────────────────────────────────────────────
    private static readonly ImmutableArray<Section> _sections =
    [
        new("checkpoints", "Checkpoints"),
        new("loras", "LoRAs"),
        new("vae", "VAEs"),
        new("controlnet", "ControlNets"),
        new("clip", "CLIP"),
        new("clip_vision", "CLIP Vision"),
        new("diffusion_models", "Diffusion"),
        new("upscale_models", "Upscalers"),
        new("embeddings", "Embeddings")
    ];

    private readonly ComfyClient _client;
    // private readonly INotifier?  _notifier;

    public ModelCatalog(ComfyClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Return the model catalog section policy.
    ///
    /// The model browser should not define what the ComfyUI-side model surface
    /// is. That vocabulary belongs with the catalog actor that fetches and
    /// refreshes it.
    /// </summary>
    public ImmutableArray<Section> GetSections() => _sections;

    public string? GetPinFolderHint(PinDef pin)
        => PinAcceptsModel(pin) ? ModelPinFolderHint(pin) : null;

    // ── Pin heuristics ─────────────────────────────────────────────────────

    private static bool HasModelExtension(object? value)
    {
        if (value is not string s) return false;
        string lo = s.ToLowerInvariant();
        return lo.Contains(".ckpt") || lo.Contains(".pt") || lo.Contains(".pth")
               || lo.Contains(".bin") || lo.Contains(".safetensors") || lo.Contains(".gguf");
    }

    private static bool PinAcceptsModel(PinDef pin)
    {
        List<string>? options  = pin.Options;
        string        pinName  = pin.Name.ToLowerInvariant();
        string        typeName = pin.TypeName.ToLowerInvariant();
        if (options is not null && options.Take(8).Any(HasModelExtension)) return true;

        string[] nameTokens = new[] { "model", "ckpt", "checkpoint", "lora", "vae", "control", "clip", "embedding", "upscale" };
        if (nameTokens.Any(t => pinName.Contains(t))) return true;
        string[] typeTokens = new[] { "model", "vae", "clip", "control" };
        return typeTokens.Any(t => typeName.Contains(t));
    }

    private static string? ModelPinFolderHint(PinDef pin)
    {
        string lo = pin.Name.ToLowerInvariant();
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
        INodeProvider nodeProvider,
        NodeKey node,
        Func<PinDef, bool> editable)
    {
        GraphNode? graphNode = workflow.GetNodes().FirstOrDefault(n => n.id == node);
        if (graphNode is null) return [];
        NodeDef? tdef = ResolveNodeDef(nodeProvider, graphNode.typeId);
        if (tdef is null) return [];
        string                      label   = string.IsNullOrEmpty(tdef.Label) ? tdef.TypeId : tdef.Label;
        List<ModelAssignmentTarget> targets = [];
        foreach (PinDef pin in tdef.Inputs)
        {
            if (!editable(pin)) continue;
            string? hint = GetPinFolderHint(pin);
            if (hint is null) continue;
            string val = (graphNode.@params.TryGetValue(pin.Name, out NodeValue? pv) ? pv : pin.Default)?.ToString() ?? "";
            targets.Add(new ModelAssignmentTarget(
                graphNode.id,
                label,
                pin.Name,
                val,
                hint));
        }
        return targets;
    }

    private static NodeDef? ResolveNodeDef(INodeProvider provider, NodeTypeKey type) =>
        provider.GetNodeDef(type);

    public void Assign(WorkflowGraph workflow, NodeKey node, string pinName, string modelName)
    {
        workflow.SetNodeParam(node, pinName, new ComfyValue.Text(modelName));
        // _notifier?.Push($"Assigned {modelName} -> {pinName}", 2.5);
    }

    public void RequestCatalog(Action<IReadOnlyDictionary<string, List<string>>> onLoaded)
    {
        if (!_client.IsConnected)
        {
            _log.TraceEvent("model_catalog.fetch.aborted", "reason=disconnected");
            onLoaded(new Dictionary<string, List<string>>());
            return;
        }
        _log.TraceEvent("model_catalog.fetch.requested", _client.Address);

        ComfyClient client = _client;
        AsyncThread.Run(async () =>
        {
            Dictionary<string, List<string>> models = new();
            foreach (Section section in _sections)
            {
                List<string> list = section.Name == "embeddings"
                    ? await client.GetEmbeddingsAsync()
                    : await client.GetModelsAsync(section.Name);
                list.Sort(StringComparer.Ordinal);
                models[section.Name] = list;
            }
            int optionCount = models.Values.Sum(l => l.Count);
            _log.TraceEvent("model_catalog.fetch.loaded",
                $"sections={models.Count} options={optionCount}");
            onLoaded(models);
        });
    }
}
