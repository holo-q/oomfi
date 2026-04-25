namespace Oomfi;

/// <summary>
/// Execution/run identity shared by live preview and completed outputs.
///
/// Direct port of Python <c>oomfi.session.prompt_run.PromptRun</c>.
/// </summary>
public class PromptRun
{
    public required string id;
    public required string wid;
    public required int    ordinal;

    public int?    queueNumber;
    public string? activeNodeID;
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
    public List<string> outputIds = [];

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    public void OnStart(string? nid = null)
    {
        this.status       =   "running";
        this.activeNodeID =   nid;
        this.startedAt    ??= UnixNow();
        // TracePromptRun(ppid, "mark_prompt_started");
    }

    public void OnActiveNode(string? nid = null)
    {
        this.activeNodeID = nid;
        // TracePromptRun(ppid, "mark_prompt_node");
    }

    public void OnFinished(string status, string? errorMessage = null)
    {
        this.status       = status;
        this.errorMessage = errorMessage;
        this.finishedAt   = UnixNow();
        this.activeNodeID = null;
        // TracePromptRun(ppid, "mark_prompt_finished");
    }
}
