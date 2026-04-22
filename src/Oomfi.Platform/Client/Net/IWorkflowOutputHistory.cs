namespace Oomfi.Platform;

/// <summary>
/// Prompt/run tracking for queue-accepted prompts. Oomfi.Platform sits below
/// Oomfi.Session in the dependency stack, so QueueController can only reach
/// the concrete history via this interface — the concrete type is in
/// <c>Oomfi/Session/WorkflowOutputHistory.cs</c> and implements this seam.
///
/// Python counterpart: <c>oomfi.session.workflow_output_history.WorkflowOutputHistory</c>.
/// </summary>
public interface IWorkflowOutputHistory
{
    void BindPrompt(string promptId, string workflowId, string? workflowLabel = null, int? queueNumber = null);
}
