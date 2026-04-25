namespace Oomfi;

/// <summary>
/// Execution/run identity shared by live preview and completed outputs.
///
/// Direct port of Python <c>oomfi.session.prompt_run.PromptRun</c>.
/// </summary>
public class PromptRun
{
    public required PromptId   prompt;
    public required WorkflowId workflow;
    public required int        ordinal;

    public int?    queueNumber;
    public NodeId? activeNode;
    public string  status   = "queued";
    public double  queuedAt = UnixNow();
    public double? startedAt;
    public double? finishedAt;
    public double? lastPreviewAt;
    public double? lastOutputAt;
    public string? errorMessage;

    // Pure runtime collection — accumulated as outputs arrive for this
    // prompt. Not persisted, not in the JSON source-gen context, so it
    // lives as a field per project convention. See
    // WorkflowOutputHistory where the list is appended/replaced.
    public List<OutputId> outputs = [];

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    public void OnStart(string? node = null)
    {
        this.status     =   "running";
        this.activeNode =   NodeId.FromNullable(node);
        this.startedAt  ??= UnixNow();
        // TracePromptRun(prompt, "mark_prompt_started");
    }

    public void OnActiveNode(string? node = null)
    {
        this.activeNode = NodeId.FromNullable(node);
        // TracePromptRun(prompt, "mark_prompt_node");
    }

    public void OnFinished(string status, string? errorMessage = null)
    {
        this.status       = status;
        this.errorMessage = errorMessage;
        this.finishedAt   = UnixNow();
        this.activeNode = null;
        // TracePromptRun(prompt, "mark_prompt_finished");
    }
}
