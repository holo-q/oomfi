namespace Oomfi;

/// <summary>
/// Execution/run identity shared by live preview and completed outputs.
///
/// Direct port of Python <c>oomfi.session.prompt_run.PromptRun</c>.
/// </summary>
public sealed class PromptRun
{
    public required string       PromptId      { get; init; }
    public required string       WorkflowId    { get; init; }
    public required int          Ordinal       { get; init; }
    public          string       WorkflowLabel { get; set; } = string.Empty;
    public          int?         QueueNumber   { get; set; }
    public          string       Status        { get; set; } = "queued";
    public          double       QueuedAt      { get; set; } = UnixNow();
    public          double?      StartedAt     { get; set; }
    public          double?      FinishedAt    { get; set; }
    public          double?      LastPreviewAt { get; set; }
    public          double?      LastOutputAt  { get; set; }
    public          string?      ActiveNodeId  { get; set; }
    public          string?      ErrorMessage  { get; set; }
    // Pure runtime collection — accumulated as outputs arrive for this
    // prompt. Not persisted, not in the JSON source-gen context, so it
    // lives as a field per project convention. See
    // WorkflowOutputHistory where the list is appended/replaced.
    public          List<string> outputIds     = new();

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
