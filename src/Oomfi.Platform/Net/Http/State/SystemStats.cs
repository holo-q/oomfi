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
    public JsonObject       System  { get; set; } = new();
    public List<DeviceInfo> Devices { get; set; } = new();
    public JsonObject?      Extra   { get; set; }

    public string ComfyuiVersion => ComfyJson.String(System, "comfyui_version");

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
                    Name           = ComfyJson.String(dd, "name"),
                    Type           = ComfyJson.String(dd, "type"),
                    Index          = ComfyJson.Int(dd, "index"),
                    VramTotal      = ComfyJson.Long(dd, "vram_total"),
                    VramFree       = ComfyJson.Long(dd, "vram_free"),
                    TorchVramTotal = ComfyJson.Long(dd, "torch_vram_total"),
                    TorchVramFree  = ComfyJson.Long(dd, "torch_vram_free")
                });
            }
        }

        return new SystemStats
        {
            System  = ComfyJson.CloneObject(data["system"]) ?? new JsonObject(),
            Devices = devs,
            Extra   = ComfyJson.ExtraOrNull(data, "system", "devices")
        };
    }

    public static SystemStats FromRaw(IReadOnlyDictionary<string, object?> data)
    {
        JsonNode? json = JsonSerializer.SerializeToNode(data);
        return FromJson(json);
    }
}
