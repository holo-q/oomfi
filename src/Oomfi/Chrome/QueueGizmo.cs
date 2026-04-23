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
    public new const string Id = "queue";
    private const string Label = "Queue";
    private const string Icon = "";

    public override string GizmoId => Id;
    public override string GizmoLabel => Label;
    public override string GizmoIcon => Icon;
    public override GizmoAnchor GizmoAnchor => Vibekit.Canvas.GizmoAnchor.BottomRight;
    public override bool IsSystem => false;
    public override bool DefaultVisible => true;

    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.queue.gizmo");

    // Natural footprint used for corner-anchor stacking.
    private const float CardWidthPx = 260.0f;
    private const float CardHeightPx = 140.0f;
    private const int PendingMin = 1;
    private const int PendingMax = 24;
    private const float RowPx = 18.0f;
    private const float SectionGapPx = 8.0f;
    private const float PaddingPx = 20.0f;

    private AppNet? server;
    private WorkflowOutputHistory? outputHistory;
    private WorkflowLabelFn workflowLabel = _ => "";
    private int maxPending = 5;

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
        this.server = server;
        this.outputHistory = outputHistory;
        this.workflowLabel = workflowLabel;
        trace.TraceEvent("queue.gizmo.bound", $"address={server.Address}");
    }

    private QueuePeekState? PeekState()
    {
        var liveServer = server;
        if (liveServer is null) return null;
        var view = liveServer.ExecutionView();
        return QueuePeek.BuildState(new ExecViewAdapter(view), liveServer.QueueStatus);
    }

    // Structural adapter: ServerExecutionView lives in Oomfi.Platform and
    // can't know about Oomfi.IQueueLiveView (dep flows the other way), so
    // the queue gizmo bridges the two with this tiny record.
    private sealed record ExecViewAdapter(ServerExecutionView V) : IQueueLiveView
    {
        public bool Executing => V.Executing;
        public int QueueRemaining => V.QueueRemaining;
        public string? PromptId => V.PromptId;
    }

    private float MeasureHeightPx(QueuePeekState? state)
    {
        if (state is null) return CardHeightPx;
        var rows = QueuePeek.CalcRowCount(state, maxPending);
        return Math.Max(CardHeightPx, PaddingPx + rows * RowPx + SectionGapPx);
    }

    public override GizmoSize? Measure(GizmoContext ctx)
    {
        var state = PeekState();
        if (state is null || !state.Visible) return null;

        var width = CardWidthPx / Math.Max(ctx.ScaleX, 1e-6f);
        var height = (FloatingGizmoWindow.GetFloatingPanelWindowChromeHeight() + MeasureHeightPx(state))
                     / Math.Max(ctx.ScaleY, 1e-6f);
        return new GizmoSize(width, height);
    }

    public override bool GuiConfig()
    {
        var changed = false;
        ImGui.TextDisabled("Peek density");
        ImGui.SetNextItemWidth(120);
        var v = maxPending;
        if (ImGui.DragInt("Max pending", ref v, 0.2f, PendingMin, PendingMax, "%d"))
        {
            maxPending = Math.Clamp(v, PendingMin, PendingMax);
            changed = true;
        }
        return changed;
    }

    public override Dictionary<string, object> GetConfig() =>
        new() { ["max_pending"] = maxPending };

    public override void SetConfig(IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue("max_pending", out var v) && v is int i)
        {
            maxPending = Math.Clamp(i, PendingMin, PendingMax);
        }
    }

    public override void Draw(GizmoContext ctx)
    {
        var liveServer = server;
        var history = outputHistory;
        var state = PeekState();
        if (liveServer is null || history is null || state is null || !state.Visible) return;

        var widthPx = Math.Max(120.0f, (ctx.Right - ctx.Left) * ctx.ScaleX);

        // Interactive gizmo surfaces need a real ImGui window so widgets
        // participate in hover/click routing while the queue body remains
        // host-agnostic and reusable by toolbar/card surfaces.
        var spec = new FloatingGizmoWindowSpec(
            WindowId: $"##queue_gizmo_{GetHashCode()}",
            WindowTitle: GizmoLabel,
            Pos: ctx.ToScreen(ctx.Left, ctx.Top),
            WidthPx: widthPx,
            MinWidthPx: 120.0f,
            WindowIcon: GizmoIcon);

        using var opened = FloatingGizmoWindow.OpenPanelWindow(spec);
        if (!opened.Opened) return;

        QueuePeek.GuiQueuePeek(
            state,
            workflowLabel,
            promptId => RunLabelFor(history, promptId),
            maxPending: maxPending);
    }

    private static IRunLabel? RunLabelFor(WorkflowOutputHistory history, string? promptId)
    {
        var run = history.RunForPrompt(promptId);
        return run is null ? null : new PromptRunLabel(run);
    }

    private sealed class PromptRunLabel : IRunLabel
    {
        private readonly PromptRun run;

        public PromptRunLabel(PromptRun run)
        {
            this.run = run;
        }

        public string WorkflowLabel => run.WorkflowLabel;
        public string? WorkflowId => run.WorkflowId;
        public string Status => run.Status;
    }
}
