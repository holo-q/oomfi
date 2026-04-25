namespace Oomfi.Platform;

/// <summary>
/// Deferred "assign this image to that pin" ticket — held until the bytes
/// are uploaded and the workflow/node are available on the GUI thread.
/// </summary>
public sealed record PendingNodeImageAssignment(
    WorkflowId Workflow,
    NodeKey Node,
    string PinName,
    string ImagePath,
    byte[] ImageBytes,
    string FolderType = "input");
