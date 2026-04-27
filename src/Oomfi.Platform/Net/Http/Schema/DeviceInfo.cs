namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// A single compute device from <c>system_stats.devices[]</c>.
/// Port of <c>client/device_info.py:DeviceInfo</c>.
/// </summary>
public sealed class DeviceInfo
{
    public string Name           { get; set; } = "";
    public string Type           { get; set; } = ""; // 'cuda', 'cpu', etc.
    public int    Index          { get; set; }
    public long   VramTotal      { get; set; }
    public long   VramFree       { get; set; }
    public long   TorchVramTotal { get; set; }
    public long   TorchVramFree  { get; set; }

    public long   VramUsed          => VramTotal - VramFree;
    public double VramUsageFraction => VramTotal != 0 ? (double)VramUsed / VramTotal : 0.0;
}
