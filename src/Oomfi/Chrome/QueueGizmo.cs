using Vibekit.Canvas;

namespace Oomfi;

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
/// </summary>
public sealed class QueueGizmo : Gizmo, IBindableCanvasGizmo
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.queue.gizmo");

    public override string      GizmoID        => "queue";
    public override string      GizmoLabel     => "Queue";
    public override string      GizmoIcon      => "";
    public override GizmoAnchor GizmoAnchor    => GizmoAnchor.BottomRight;
    public override bool        IsSystem       => false;
    public override bool        DefaultVisible => true;


    // Natural footprint used for corner-anchor stacking.
    private const float CARD_WIDTH_PX  = 260.0f;
    private const float CARD_HEIGHT_PX = 140.0f;
    private const int   PENDING_MIN    = 1;
    private const int   PENDING_MAX    = 24;
    private const float ROW_PX         = 18.0f;
    private const float SECTION_GAP_PX = 8.0f;
    private const float PADDING_PX     = 20.0f;

    private AppNet?                _server;
    private WorkflowOutputHistory? _outputHistory;
    private WorkflowLabelFn        _workflowLabel = _ => "";
    private int                    _maxPending    = 5;

    public void Bind(object target)
    {
        if (target is not GizmoBindArgs args || args.Values.Count < 3) return;
        if (args.Values[0] is not AppNet server) return;
        if (args.Values[1] is not WorkflowOutputHistory outputHistory) return;
        if (args.Values[2] is not WorkflowLabelFn workflowLabel) return;
        Bind(server, outputHistory, workflowLabel);
    }

    public void Bind(AppNet server, WorkflowOutputHistory outputHistory, WorkflowLabelFn workflowLabel)
    {
        _server        = server;
        _outputHistory = outputHistory;
        _workflowLabel = workflowLabel;
        log.TraceEvent("queue.gizmo.bound", $"address={server.Address}");
    }

    private QueuePeekState? PeekState()
    {
        AppNet? liveServer = _server;
        if (liveServer is null) return null;
        ServerExecutionView view = liveServer.ExecutionView();
        return QueuePeek.BuildState(new ExecViewAdapter(view), liveServer.QueueStatus);
    }

    // Structural adapter: ServerExecutionView lives in Oomfi.Platform and
    // can't know about Oomfi.IQueueLiveView (dep flows the other way), so
    // the queue gizmo bridges the two with this tiny record.
    private sealed record ExecViewAdapter(ServerExecutionView V) : IQueueLiveView
    {
        public bool    Executing      => V.Executing;
        public int     QueueRemaining => V.QueueRemaining;
        public string? PromptId       => V.PromptId;
    }

    private float MeasureHeightPx(QueuePeekState? state)
    {
        if (state is null) return CARD_HEIGHT_PX;
        int rows = QueuePeek.CalcRowCount(state, _maxPending);
        return Math.Max(CARD_HEIGHT_PX, PADDING_PX + rows * ROW_PX + SECTION_GAP_PX);
    }

    public override GizmoSize? Measure(GizmoContext ctx)
    {
        QueuePeekState? state = PeekState();
        if (state is null || !state.Visible) return null;

        float width = CARD_WIDTH_PX / Math.Max(ctx.ScaleX, 1e-6f);
        float height = (FloatingGizmoWindow.GetFloatingPanelWindowChromeHeight() + MeasureHeightPx(state))
                       / Math.Max(ctx.ScaleY, 1e-6f);
        return new GizmoSize(width, height);
    }

    public override bool GuiConfig()
    {
        bool changed = false;
        ig.TextDisabled("Peek density");
        ig.SetNextItemWidth(120);
        int v = _maxPending;
        if (ig.DragInt("Max pending", ref v, 0.2f, PENDING_MIN, PENDING_MAX, "%d"))
        {
            _maxPending = Math.Clamp(v, PENDING_MIN, PENDING_MAX);
            changed     = true;
        }
        return changed;
    }

    // Keys derived via nameof(QueueGizmoConfig.*) so the schema record in
    // QueueGizmoConfig.cs is the single source of truth for serialized names.
    public override Dictionary<string, object> GetConfig() => new()
    {
        [nameof(QueueGizmoConfig.MaxPending)] = _maxPending
    };

    public override void SetConfig(IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue(nameof(QueueGizmoConfig.MaxPending), out object? v) && v is int i)
        {
            _maxPending = Math.Clamp(i, PENDING_MIN, PENDING_MAX);
        }
    }

    public override void Draw(GizmoContext ctx)
    {
        AppNet?                liveServer = _server;
        WorkflowOutputHistory? history    = _outputHistory;
        QueuePeekState?        state      = PeekState();
        if (liveServer is null || history is null || state is null || !state.Visible) return;

        float widthPx = Math.Max(120.0f, (ctx.Right - ctx.Left) * ctx.ScaleX);

        // Interactive gizmo surfaces need a real ImGui window so widgets
        // participate in hover/click routing while the queue body remains
        // host-agnostic and reusable by toolbar/card surfaces.
        FloatingGizmoWindowSpec spec = new(
            $"##queue_gizmo_{GetHashCode()}",
            GizmoLabel,
            ctx.ToScreen(ctx.Left, ctx.Top),
            widthPx,
            120.0f,
            GizmoIcon);

        using FloatingHostScope opened = FloatingGizmoWindow.OpenPanelWindow(spec);
        if (!opened.Opened) return;

        QueuePeek.GuiQueuePeek(
            state,
            _workflowLabel,
            promptId => RunLabelFor(history, promptId),
            maxPending: _maxPending);
    }

    private static IRunLabel? RunLabelFor(WorkflowOutputHistory history, string? promptId)
    {
        PromptRun? run = history.RunForPrompt(promptId);
        return run is null ? null : new PromptRunLabel(run);
    }

    private sealed class PromptRunLabel : IRunLabel
    {
        private readonly PromptRun _run;

        public PromptRunLabel(PromptRun run)
        {
            _run = run;
        }

        public string  WorkflowLabel => _run.WorkflowLabel;
        public string? WorkflowId    => _run.WorkflowId;
        public string  Status        => _run.Status;
    }
}
