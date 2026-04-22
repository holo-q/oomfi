namespace Oomfi.Platform;

/// <summary>
/// One section in the ComfyUI model catalog (checkpoints, loras, vae, ...).
/// Port of <c>client/model_catalog_section.py:ModelCatalogSection</c>.
/// </summary>
public sealed record ModelCatalogSection(string Name, string Label);
