namespace Oomfi.Platform;

/// <summary>
/// App-side workspace contract: tab lookup/create, labels, activation, and
/// routing of user actions from platform surfaces back to the app.
///
/// Platform surfaces never reach into the concrete Workspace directly.
/// </summary>
public interface IWorkflowWorkspace
{
    IReadOnlyList<IWorkflowTab> Tabs   { get; }
    IWorkflowTab?               Active { get; }
    IWorkflowTab? FindById(string? workflowId);
    IWorkflowTab GetOrCreate(string workflowId, string? label = null);
    IWorkflowTab Create(string label, WorkflowGraph workflow);
    string LabelFor(string? workflowId);
    void Activate(IWorkflowTab tab);
    bool SelectOutputEntry(OutputEntry entry, bool focusWorkflow = false);
    bool RevealOutputEntry(OutputEntry entry, string target = "bench");
}

public interface IWorkflowTab
{
    string         ID       { get; }
    string         Label    { get; }
    WorkflowGraph? Workflow { get; }
}
