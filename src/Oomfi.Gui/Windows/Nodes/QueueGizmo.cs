namespace Oomfi.Gui.Windows.Nodes;

/// <summary>
/// QueueGizmo — floating host for the shared queue peek body.
///
/// Pairs with the <see cref="RunnerGizmo"/> at the other corner of the node
/// canvas. Where Runner owns the primary "go / stop" affordances, this host
/// owns the separate queue card. The queue body itself stays host-agnostic:
/// live execution state decides whether the queue is present at all, while
/// the optional queue snapshot fills in detailed running/pending rows.
///
/// That split keeps the truth lane ready for two visual hosts:
///   - a queue section embedded in the shared top toolbar
///   - a separate floating queue peek card (this gizmo)
///
/// The floating card carries a visible title row so the host has a stable
/// label/icon contract and the measured height includes the chrome.
///
/// TODO[integration]: Gizmo base (vibekit/canvas W1-W11), FloatingGizmoWindowSpec.
/// </summary>
public sealed class QueueGizmo
{
    public const string GizmoId = "queue";
    public const string GizmoLabel = "Queue";

    // Natural footprint used for corner-anchor stacking.
    private const float CardWidthPx = 260.0f;
    private const float CardHeightPx = 140.0f;
    private const int PendingMin = 1;
    private const int PendingMax = 24;

    private object? _server;                 // TODO[integration]: AppNet (W14)
    private object? _outputHistory;          // TODO[integration]: WorkflowOutputHistory (W14)
    private Func<string?, string> _workflowLabel = _ => "";
    private int _maxPending = 5;

    public void Bind(object server, object outputHistory, Func<string?, string> workflowLabel)
    {
        _server = server;
        _outputHistory = outputHistory;
        _workflowLabel = workflowLabel;
    }

    public bool GuiConfig()
    {
        var changed = false;
        ImGui.TextDisabled("Peek density");
        ImGui.SetNextItemWidth(120);
        var v = _maxPending;
        if (ImGui.DragInt("Max pending", ref v, 0.2f, PendingMin, PendingMax, "%d"))
        {
            _maxPending = Math.Clamp(v, PendingMin, PendingMax);
            changed = true;
        }
        return changed;
    }

    public IReadOnlyDictionary<string, object> GetConfig() =>
        new Dictionary<string, object> { ["max_pending"] = _maxPending };

    public void SetConfig(IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue("max_pending", out var v) && v is int i)
            _maxPending = Math.Clamp(i, PendingMin, PendingMax);
    }

    public void Draw(object ctx)
    {
        // TODO[integration]: floating_panel_window + gui_queue_peek
    }
}
