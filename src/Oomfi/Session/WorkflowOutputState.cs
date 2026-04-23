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
    public          OutputEntry?      LivePreview      { get; set; }
    public          List<OutputEntry> Outputs          { get; set; } = new();
    public          string?           SelectedOutputId { get; set; }
}
