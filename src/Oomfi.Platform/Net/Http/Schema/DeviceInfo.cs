namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// A single compute device from <c>system_stats.devices[]</c>.
/// Port of <c>client/device_info.py:DeviceInfo</c>.
/// </summary>
public sealed class DeviceInfo
{
    public string Name           = "";
    public string Type           = ""; // 'cuda', 'cpu', etc.
    public int    Index;
    public long   VramTotal;
    public long   VramFree;
    public long   TorchVramTotal;
    public long   TorchVramFree;

    public long   VramUsed          => VramTotal - VramFree;
    public double VramUsageFraction => VramTotal != 0 ? (double)VramUsed / VramTotal : 0.0;
}
