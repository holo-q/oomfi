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
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.bench");

    private string? _lastMediaSignature;

    public override string  Title => "Bench";
    public override string? Icon  => null;

    public BenchWindow(OomfiApp app) : base(app) { }

    public override void GUI_Inside()
    {
        TraceMediaTarget();
        GuiGizmoButton();
        GUI_Toolbar();
        GuiCanvasFrame();
    }

    public override IMediaEntry? GetMediaEntry()
    {
        NodeOutput? entry = ActiveEntry();
        return entry is null ? null : new OutputMediaEntry(entry);
    }

    public override string? GetMediaSignature(IMediaEntry entry)
    {
        _ = entry;
        return GetMediaSignature(ActiveEntry());
    }

    private NodeOutput? ActiveEntry()
    {
        WorkflowId? workflow = App.ActiveWorkflow;
        return App.workspace.GetDisplayEntry(workflow);
    }


    private string? GetMediaSignature(NodeOutput? entry)
    {
        _ = entry;
        WorkflowId?  workflow = App.ActiveWorkflow;
        WorkflowTab? tab      = workflow is { } workflowId ? App.workspace[workflowId] : null;
        if (tab is null) return null;
        if (tab.livePreview is not null)
            return $"preview:{tab.livePreview.prompt?.ToString() ?? workflow?.ToString() ?? ""}";

        NodeOutput? selected = App.workspace.GetDisplayEntry(workflow);
        return selected is null ? null : $"output:{selected.output}";
    }

    private void GUI_Toolbar()
    {
        GuiMediaToolbar();

        WorkflowId?               workflow = App.ActiveWorkflow;
        IReadOnlyList<NodeOutput> entries  = App.workspace.EntriesForWorkflow(workflow);
        if (entries.Count == 0) ig.BeginDisabled();

        NodeOutput? current   = ActiveEntry();
        string?     currentId = current?.output;
        if (ig.Button("Prev"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow={workflow} current_output={currentId}");
            if (workflow is { } workflowId) App.workspace.Activate(workflowId);
            App.workspace.SelectRelativeHistoryEntry(1, workflow);
        }
        ig.SameLine();
        if (ig.Button("Next"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow={workflow} current_output={currentId}");
            App.workspace.SelectRelativeHistoryEntry(-1, workflow);
        }

        if (entries.Count == 0) ig.EndDisabled();

        ig.SameLine();
        if (ig.Button("History"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=open_history workflow={workflow}");
            App.OpenWindow(App.history);
        }

        ig.Separator();
    }

    private readonly struct OutputMediaEntry : IMediaEntry
    {
        private readonly NodeOutput _entry;

        public OutputMediaEntry(NodeOutput entry)
        {
            _entry = entry;
        }

        public nint TextureId => _entry.texture?.ImGuiId ?? 0;
        public int  Width     => _entry.width;
        public int  Height    => _entry.height;
    }

    // TRACING
    // ----------------------------------------

    private void TraceMediaTarget()
    {
        WorkflowId?  workflow  = App.ActiveWorkflow;
        WorkflowTab? tab       = workflow is { } workflowId ? App.workspace[workflowId] : null;
        NodeOutput?  entry     = ActiveEntry();
        string?      signature = GetMediaSignature(entry);
        string?      prev      = _lastMediaSignature;
        if (prev == signature) return;

        _log.TraceTransition(
            "bench.media.target",
            prev ?? "<none>",
            signature ?? "<none>");
        string workflowLabel = workflow is null
            ? "<none>"
            : App.workspace[workflow]?.Name ?? "<missing>";
        _log.TraceEvent(
            "bench.media.target.detail",
            $"workflow={workflow} workflow_label={workflowLabel} " +
            $"output={entry?.output} prompt={entry?.prompt} node={entry?.node} " +
            $"live_preview={tab?.livePreview?.output}");
        _lastMediaSignature = signature;
    }
}
