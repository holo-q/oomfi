namespace Oomfi.Platform;

/// <summary>
/// Parsed <c>GET /system_stats</c> response.
///
/// Contains ComfyUI system info (version, args, OS) and a list of
/// compute devices with VRAM stats.
/// Port of <c>client/system_stats.py:SystemStats</c>.
/// </summary>
public sealed class SystemStats
{
    public Dictionary<string, object?> System { get; set; } = new();
    public List<DeviceInfo> Devices { get; set; } = new();

    public string ComfyuiVersion
        => System.TryGetValue("comfyui_version", out var v) && v is string s ? s : "";

    public static SystemStats FromRaw(IReadOnlyDictionary<string, object?> data)
    {
        var devs = new List<DeviceInfo>();
        if (data.TryGetValue("devices", out var d) && d is IEnumerable<object?> list)
        {
            foreach (var entry in list)
            {
                if (entry is not IReadOnlyDictionary<string, object?> dd) continue;
                T Get<T>(string key, T fallback)
                    => dd.TryGetValue(key, out var x) && x is T t ? t : fallback;
                devs.Add(new DeviceInfo
                {
                    Name = Get("name", ""),
                    Type = Get("type", ""),
                    Index = Get("index", 0),
                    VramTotal = Get<long>("vram_total", 0),
                    VramFree = Get<long>("vram_free", 0),
                    TorchVramTotal = Get<long>("torch_vram_total", 0),
                    TorchVramFree = Get<long>("torch_vram_free", 0),
                });
            }
        }
        return new SystemStats
        {
            System = data.TryGetValue("system", out var s)
                && s is IReadOnlyDictionary<string, object?> sd
                    ? new Dictionary<string, object?>(sd) : new(),
            Devices = devs,
        };
    }
}
