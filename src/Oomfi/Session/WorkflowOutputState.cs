namespace Oomfi;

/// <summary>
/// Output timeline for one workflow tab.
///
/// Direct port of Python <c>oomfi.session.workflow_output_state.WorkflowOutputState</c>.
/// </summary>
public sealed class WorkflowOutputState
{
    public required string            WorkflowId       { get; init; }
    public          string            WorkflowLabel    { get; set; } = string.Empty;
    public          string?           ActivePromptId   { get; set; }

    // Runtime slots. Not persisted (WorkflowOutputHistory mutates these
    // in place as live previews and final outputs stream in), not in the
    // JSON source-gen context, so fields per project convention.
    public          OutputEntry?      livePreview;
    public          List<OutputEntry> outputs          = new();

    public          string?           SelectedOutputId { get; set; }
}
