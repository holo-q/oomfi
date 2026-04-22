namespace Oomfi.Platform;

/// <summary>
/// Status block within a history entry.
/// Port of <c>client/history_status.py:HistoryStatus</c>.
/// </summary>
public sealed class HistoryStatus
{
    public string StatusStr { get; set; } = "";
    public bool Completed { get; set; }
    public List<object?> Messages { get; set; } = new();
}
