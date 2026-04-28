using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Schema;

namespace Oomfi.Platform.Net.Http.State;

/// <summary>
/// Parsed <c>GET /system_stats</c> response.
///
/// Contains ComfyUI system info (version, args, OS) and a list of
/// compute devices with VRAM stats.
/// Port of <c>client/system_stats.py:SystemStats</c>.
/// </summary>
public sealed class SystemStats
{
    public JsonObject       system  = new();
    public List<DeviceInfo> devices = new();
    public JsonObject?      extra;

    public string ComfyuiVersion => ComfyJson.String(system, "comfyui_version");

    public static SystemStats FromJson(JsonNode? node)
    {
        JsonObject       data = ComfyJson.AsObject(node);
        List<DeviceInfo> devs = new();
        if (data["devices"] is JsonArray devices)
        {
            foreach (JsonNode? entry in devices)
            {
                if (entry is not JsonObject dd) continue;
                devs.Add(new DeviceInfo
                {
                    name           = ComfyJson.String(dd, "name"),
                    type           = ComfyJson.String(dd, "type"),
                    index          = ComfyJson.Int(dd, "index"),
                    vramTotal      = ComfyJson.Long(dd, "vram_total"),
                    vramFree       = ComfyJson.Long(dd, "vram_free"),
                    torchVramTotal = ComfyJson.Long(dd, "torch_vram_total"),
                    torchVramFree  = ComfyJson.Long(dd, "torch_vram_free")
                });
            }
        }

        return new SystemStats
        {
            system  = ComfyJson.CloneObject(data["system"]) ?? new JsonObject(),
            devices = devs,
            extra   = ComfyJson.ExtraOrNull(data, "system", "devices")
        };
    }

    public static SystemStats FromRaw(IReadOnlyDictionary<string, object?> data)
    {
        JsonNode? json = JsonSerializer.SerializeToNode(data);
        return FromJson(json);
    }
}
