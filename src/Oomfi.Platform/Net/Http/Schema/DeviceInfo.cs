namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// A single compute device from <c>system_stats.devices[]</c>.
/// Port of <c>client/device_info.py:DeviceInfo</c>.
/// </summary>
public sealed class DeviceInfo
{
    public string name           = "";
    public string type           = ""; // 'cuda', 'cpu', etc.
    public int    index;
    public long   vramTotal;
    public long   vramFree;
    public long   torchVramTotal;
    public long   torchVramFree;

    public long   VramUsed          => vramTotal - vramFree;
    public double VramUsageFraction => vramTotal != 0 ? (double)VramUsed / vramTotal : 0.0;
}
