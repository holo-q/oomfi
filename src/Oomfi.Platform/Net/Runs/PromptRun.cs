using Oomfi.Platform.Ids;

namespace Oomfi.Platform.Net.Runs;

/// <summary>
/// Execution/run identity shared by live preview and completed artifacts.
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
    public double? lastArtifactAt;
    public string? errorMessage;

    // Pure runtime collection — accumulated as artifacts arrive for this
    // prompt. Not persisted, not in the JSON source-gen context; WorkflowTab
    // owns the entries and appends these ids as result images arrive.
    public List<ArtifactId> artifacts = [];

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    public void OnStart(NodeId? node = null)
    {
        this.status     =   "running";
        this.activeNode =   node;
        this.startedAt  ??= UnixNow();
        // TracePromptRun(prompt, "mark_prompt_started");
    }

    public void OnActiveNode(NodeId? node = null)
    {
        this.activeNode = node;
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
