namespace Oomfi.Client.Net;

/// <summary>
/// Prompt/run tracking for queue-accepted prompts. Python counterpart:
/// <c>oomfi.session.workflow_output_history.WorkflowOutputHistory</c>.
///
/// QueueController calls <c>BindPrompt(prompt_id, workflow_id, ...)</c> each
/// time the server accepts a queued prompt, so outputs arriving later on the
/// WebSocket can be attributed back to the originating workflow tab.
///
/// TODO[integration]: replace with direct reference to the Oomfi.Session
/// port once that sibling worker lands.
/// </summary>
public interface IWorkflowOutputHistory
{
    void BindPrompt(string promptId, string workflowId, string workflowLabel, int? queueNumber);
}
