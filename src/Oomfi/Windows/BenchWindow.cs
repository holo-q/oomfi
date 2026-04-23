using System.Reflection;
using Vibekit.Canvas;

namespace Oomfi;

/// <summary>
/// Bench window — centered media viewer for the active workflow output.
///
/// Bench is intentionally thin. The interaction model belongs to vibekit's
/// media canvas substrate: screen-space backdrop, centered world-space image,
/// controller-owned pan/zoom/double-click fit. Oomfi's responsibility is only
/// selecting which workflow output is currently being shown.
/// </summary>
public sealed class BenchWindow : MediaCanvasWindow<OomfiApp>
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.bench");

    private readonly WorkflowOutputHistory _outputHistory;
    private          string?               _lastMediaSignature;

    public override string  Title => "Bench";
    public override string? Icon  => null;

    public BenchWindow(OomfiApp app) : base(app)
    {
        _outputHistory = ResolveOutputHistory(app);
    }

    public override void GUI_Inside()
    {
        TraceMediaTarget();
        GuiGizmoButton();
        GuiBenchToolbar();
        GuiCanvasFrame();
    }

    public override IMediaEntry? GetMediaEntry()
    {
        OutputEntry? entry = ActiveEntry();
        return entry is null ? null : new OutputMediaEntry(entry);
    }

    public override string? MediaSignature(IMediaEntry entry)
    {
        _ = entry;
        return MediaSignature(ActiveEntry());
    }

    private OutputEntry? ActiveEntry()
    {
        var workflowId = App.ActiveWorkflowId;
        return _outputHistory.GetDisplayEntry(workflowId);
    }

    private void TraceMediaTarget()
    {
        var                  workflowId = App.ActiveWorkflowId;
        WorkflowOutputState? state      = _outputHistory.GetWorkflowState(workflowId);
        OutputEntry?         entry      = ActiveEntry();
        var                  signature  = MediaSignature(entry);
        var                  prev       = _lastMediaSignature;
        if (prev == signature) return;

        _trace.TraceTransition(
            "bench.media.target",
            prev ?? "<none>",
            signature ?? "<none>");
        _trace.TraceEvent(
            "bench.media.target.detail",
            $"workflow_id={workflowId} workflow_label={App.Workspace.GetLabel(workflowId)} " +
            $"entry_id={entry?.ID} prompt_id={entry?.PromptId} node_id={entry?.NodeId} " +
            $"selected_output_id={state?.SelectedOutputId} live_preview_id={state?.LivePreview?.ID}");
        _lastMediaSignature = signature;
    }

    private string? MediaSignature(OutputEntry? entry)
    {
        _ = entry;
        var                  workflowId = App.ActiveWorkflowId;
        WorkflowOutputState? state      = _outputHistory.GetWorkflowState(workflowId);
        if (state is null) return null;
        if (state.LivePreview is not null)
            return $"preview:{state.ActivePromptId ?? workflowId ?? ""}";

        OutputEntry? selected = _outputHistory.SelectedOutput(workflowId);
        return selected is null ? null : $"output:{selected.ID}";
    }

    private void GuiBenchToolbar()
    {
        GuiMediaToolbar();

        var               workflowId = App.ActiveWorkflowId;
        List<OutputEntry> entries    = _outputHistory.GetHistoryEntries(workflowId);
        if (entries.Count == 0) ImGui.BeginDisabled();

        OutputEntry? current   = ActiveEntry();
        var          currentId = current?.ID;
        if (ImGui.Button("Prev"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow_id={workflowId} current_entry_id={currentId}");
            _outputHistory.SelectRelativeHistoryEntry(1, workflowId);
        }
        ImGui.SameLine();
        if (ImGui.Button("Next"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow_id={workflowId} current_entry_id={currentId}");
            _outputHistory.SelectRelativeHistoryEntry(-1, workflowId);
        }

        if (entries.Count == 0) ImGui.EndDisabled();

        ImGui.SameLine();
        if (App.WindowSet.history is not null && ImGui.Button("History"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=open_history workflow_id={workflowId}");
            App.OpenWindow(App.WindowSet.history);
        }

        ImGui.Separator();
    }

    private static WorkflowOutputHistory ResolveOutputHistory(OomfiApp app)
    {
        // Scoped bridge matches HistoryWindow until OomfiApp exposes a narrow
        // OutputHistory property equivalent to Python bench_window.py.
        FieldInfo? field = typeof(OomfiApp).GetField("_outputHistory",
            BindingFlags.Instance |
            BindingFlags.NonPublic);
        if (field?.GetValue(app) is WorkflowOutputHistory history)
            return history;
        throw new InvalidOperationException("BenchWindow constructed before OomfiApp output history exists.");
    }

    private readonly struct OutputMediaEntry : IMediaEntry
    {
        private readonly OutputEntry _entry;

        public OutputMediaEntry(OutputEntry entry)
        {
            _entry = entry;
        }

        public nint TextureId => _entry.TextureId;
        public int  Width     => _entry.Width;
        public int  Height    => _entry.Height;
    }
}
