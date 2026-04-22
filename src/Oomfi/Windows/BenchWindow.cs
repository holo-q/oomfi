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
public sealed class BenchWindow : MediaCanvasWindow
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.bench");

    private readonly OomfiApp _app;
    private readonly WorkflowOutputHistory _outputHistory;
    private string? _lastMediaSignature;

    public override string Id => "Bench";
    public override string Title => "Bench";

    public BenchWindow(object app)
    {
        if (app is not OomfiApp typedApp)
            throw new ArgumentException("BenchWindow requires an OomfiApp instance.", nameof(app));
        _app = typedApp;
        _outputHistory = ResolveOutputHistory(typedApp);
    }

    public override void GuiInside()
    {
        TraceMediaTarget();
        GuiGizmoButton();
        GuiBenchToolbar();
        GuiCanvasFrame();
    }

    public override IMediaEntry? GetMediaEntry()
    {
        var entry = ActiveEntry();
        return entry is null ? null : new OutputMediaEntry(entry);
    }

    public override string? MediaSignature(IMediaEntry entry)
    {
        _ = entry;
        return MediaSignature(ActiveEntry());
    }

    private OutputEntry? ActiveEntry()
    {
        var workflowId = _app.ActiveWorkflowId;
        return _outputHistory.GetDisplayEntry(workflowId);
    }

    private void TraceMediaTarget()
    {
        var workflowId = _app.ActiveWorkflowId;
        var state = _outputHistory.GetWorkflowState(workflowId);
        var entry = ActiveEntry();
        var signature = MediaSignature(entry);
        var prev = _lastMediaSignature;
        if (prev == signature) return;

        _trace.TraceTransition(
            "bench.media.target",
            prev ?? "<none>",
            signature ?? "<none>");
        _trace.TraceEvent(
            "bench.media.target.detail",
            $"workflow_id={workflowId} workflow_label={_app.Workspace.GetLabel(workflowId)} " +
            $"entry_id={entry?.Id} prompt_id={entry?.PromptId} node_id={entry?.NodeId} " +
            $"selected_output_id={state?.SelectedOutputId} live_preview_id={state?.LivePreview?.Id}");
        _lastMediaSignature = signature;
    }

    private string? MediaSignature(OutputEntry? entry)
    {
        _ = entry;
        var workflowId = _app.ActiveWorkflowId;
        var state = _outputHistory.GetWorkflowState(workflowId);
        if (state is null) return null;
        if (state.LivePreview is not null)
            return $"preview:{state.ActivePromptId ?? workflowId ?? ""}";

        var selected = _outputHistory.SelectedOutput(workflowId);
        return selected is null ? null : $"output:{selected.Id}";
    }

    private void GuiBenchToolbar()
    {
        GuiMediaToolbar();

        var workflowId = _app.ActiveWorkflowId;
        var entries = _outputHistory.GetHistoryEntries(workflowId);
        if (entries.Count == 0) ImGui.BeginDisabled();

        var current = ActiveEntry();
        var currentId = current?.Id;
        if (ImGui.Button("Prev"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow_id={workflowId} current_entry_id={currentId}");
            _outputHistory.SelectRelativeHistoryEntry(step: 1, workflowId: workflowId);
        }
        ImGui.SameLine();
        if (ImGui.Button("Next"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow_id={workflowId} current_entry_id={currentId}");
            _outputHistory.SelectRelativeHistoryEntry(step: -1, workflowId: workflowId);
        }

        if (entries.Count == 0) ImGui.EndDisabled();

        ImGui.SameLine();
        if (_app.WindowSet.History is not null && ImGui.Button("History"))
        {
            _trace.TraceEvent(
                "bench.toolbar.action",
                $"action=open_history workflow_id={workflowId}");
            _app.OpenWindow(_app.WindowSet.History);
        }

        ImGui.Separator();
    }

    private static WorkflowOutputHistory ResolveOutputHistory(OomfiApp app)
    {
        // TODO[integration]: replace this scoped bridge with
        // OomfiApp.OutputHistory once the composition root exposes the same
        // narrow collaborator property that Python bench_window.py reads.
        var field = typeof(OomfiApp).GetField("_outputHistory",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        if (field?.GetValue(app) is WorkflowOutputHistory history)
            return history;
        throw new InvalidOperationException("BenchWindow constructed before OomfiApp output history exists.");
    }

    private readonly struct OutputMediaEntry : IMediaEntry
    {
        private readonly OutputEntry _entry;

        public OutputMediaEntry(OutputEntry entry) => _entry = entry;

        public nint TextureId => _entry.TextureId;
        public int Width => _entry.Width;
        public int Height => _entry.Height;
    }
}
