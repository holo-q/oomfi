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
        string? wid = App.ActiveWorkflowID;
        return App.net.outputs.GetDisplayEntry(wid);
    }


    private string? GetMediaSignature(NodeOutput? entry)
    {
        _ = entry;
        string?              wid   = App.ActiveWorkflowId;
        WorkflowOutputState? state = net.outputs.GetHistory(wid);
        if (state is null) return null;
        if (state.livePreview is not null)
            return $"preview:{state.ActivePromptId ?? wid ?? ""}";

        NodeOutput? selected = net.outputs.SelectedOutput(wid);
        return selected is null ? null : $"output:{selected.id}";
    }

    private void GUI_Toolbar()
    {
        GuiMediaToolbar();

        string?                   wid     = App.ActiveWorkflowId;
        IReadOnlyList<NodeOutput> entries = net.outputs.GetEntriesForWorkflow(wid);
        if (entries.Count == 0) ig.BeginDisabled();

        NodeOutput? current   = ActiveEntry();
        string?     currentId = current?.id;
        if (ig.Button("Prev"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=prev workflow_id={wid} current_entry_id={currentId}");
            App.workspace.ActivateAndFocus()
            // App.net.outputs.SelectRelativeHistoryEntry(1, wid);
        }
        ig.SameLine();
        if (ig.Button("Next"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=next workflow_id={wid} current_entry_id={currentId}");
            // App.net.outputs.SelectRelativeHistoryEntry(-1, wid);
        }

        if (entries.Count == 0) ig.EndDisabled();

        ig.SameLine();
        if (ig.Button("History"))
        {
            _log.TraceEvent(
                "bench.toolbar.action",
                $"action=open_history workflow_id={wid}");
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

        public nint TextureId => _entry.textureID;
        public int  Width     => _entry.width;
        public int  Height    => _entry.height;
    }

    // TRACING
    // ----------------------------------------

    private void TraceMediaTarget()
    {
        string?              wid       = App.ActiveWorkflowID;
        WorkflowOutputState? state     = App.net.outputs.GetHistory(wid);
        NodeOutput?          entry     = ActiveEntry();
        string?              signature = GetMediaSignature(entry);
        string?              prev      = _lastMediaSignature;
        if (prev == signature) return;

        _log.TraceTransition(
            "bench.media.target",
            prev ?? "<none>",
            signature ?? "<none>");
        _log.TraceEvent(
            "bench.media.target.detail",
            $"workflow_id={wid} workflow_label={App.Workspace.GetLabel(wid)} " +
            $"entry_id={entry?.id} prompt_id={entry?.promptID} node_id={entry?.nodeID} " +
            $"selected_output_id={state?.SelectedOutputId} live_preview_id={state?.livePreview?.ID}");
        _lastMediaSignature = signature;
    }
}
