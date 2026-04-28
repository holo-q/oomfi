using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>
/// Console window — execution log display for ComfyUI events.
///
/// Shows a scrolling log of all execution events received from the WebSocket
/// connection. Each event is formatted as a timestamped line with color
/// coding:
///   Green:  execution start, node completion
///   Yellow: node start, cached nodes
///   Red:    errors
///   Gray:   progress updates
///
/// The log is bounded to prevent unbounded memory growth (circular buffer).
    /// Handlers match WsListener's typed semantic event delegates.
/// </summary>
public sealed class ConsoleWindow : BaseWindow
{
    private const int MAX_ENTRIES = 500;

    private static readonly Vec4 colInfo    = new(0.7f, 0.7f, 0.7f, 1.0f);
    private static readonly Vec4 colSuccess = new(0.3f, 0.9f, 0.3f, 1.0f);
    private static readonly Vec4 colWarn    = new(0.9f, 0.9f, 0.3f, 1.0f);
    private static readonly Vec4 colError   = new(1.0f, 0.3f, 0.3f, 1.0f);
    private static readonly Vec4 colDim     = new(0.5f, 0.5f, 0.5f, 1.0f);

    public sealed record LogEntry(double Timestamp, string Text, Vec4 Color);

    private readonly List<LogEntry> _entries    = [];
    private          bool           _autoScroll = true;
    private          string         _filterText = "";

    public override string  Title      => "Console";
    public override string? Icon       => null;
    public override string  StorageKey => "Console";

    public ConsoleWindow(AppKit app) : base(app) { }

    /// <summary>Add a log entry. Evicts oldest when exceeding MaxEntries.</summary>
    public void Log(string text, Vec4? color = null)
    {
        _entries.Add(new LogEntry(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, text, color ?? colInfo));
        if (_entries.Count > MAX_ENTRIES) _entries.RemoveAt(0);
    }

    // ── Event handlers (wired in OomfiApp.Launch) ────────────────────────

    public void OnExecutionStart(string promptId) => Log($"Execution started: {promptId}", colSuccess);
    public void OnNodeStart(string promptId, string nodeId) => Log($"  Node executing: {nodeId}", colWarn);

    public void OnNodeComplete(string promptId, string nodeId, IReadOnlyList<object> images)
    {
        // TODO[integration]: ImageRef type from Oomfi.Client (W12)
        int n      = images.Count;
        string suffix = n != 0 ? $" ({n} image{(n != 1 ? "s" : "")})" : "";
        Log($"  Node complete: {nodeId}{suffix}", colSuccess);
    }

    public void OnNodeCached(string promptId, IReadOnlyList<string> nodes) =>
        Log($"  Cached: {nodes.Count} nodes", colDim);

    public void OnNodeProgress(string promptId, string nodeId, int value, int max, float fraction)
    {
        if (max > 0) Log($"  Progress: {nodeId} {value}/{max}", colDim);
    }

    public void OnExecutionComplete(string promptId) => Log($"Execution complete: {promptId}", colSuccess);

    public void OnExecutionError(string promptId, object error)
    {
        // TODO[integration]: ExecutionError type from Oomfi.Client (W12)
        Log($"Execution ERROR: {promptId}", colError);
    }

    public void OnExecutionInterrupted(string promptId) => Log($"Execution interrupted: {promptId}", colWarn);

    // ── GUI ──────────────────────────────────────────────────────────────

    public override void GUI_Inside()
    {
        if (ig.Button("Clear")) _entries.Clear();
        ig.SameLine();
        ig.Checkbox("Auto-scroll", ref _autoScroll);
        ig.SameLine();
        ig.SetNextItemWidth(200);
        ig.InputText("##filter", ref _filterText, 256);
        ig.SameLine();
        ig.TextDisabled($"{_entries.Count} entries");
        ig.Separator();

        ig.BeginChild("log_area", new Vec2(0, 0));

        string filt = _filterText.ToLowerInvariant();
        foreach (LogEntry e in _entries)
        {
            if (filt.Length > 0 && !e.Text.ToLowerInvariant().Contains(filt)) continue;
            string t = DateTimeOffset.FromUnixTimeMilliseconds((long)(e.Timestamp * 1000)).ToLocalTime().ToString("HH:mm:ss");
            ig.TextColored(e.Color, $"[{t}] {e.Text}");
        }

        if (_autoScroll && ig.GetScrollY() >= ig.GetScrollMaxY() - 20)
            ig.SetScrollHereY(1.0f);

        ig.EndChild();
    }
}
