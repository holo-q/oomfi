namespace Oomfi.Platform;

/// <summary>Deferred native file picker request targeted at one node pin.</summary>
public sealed record PendingNodeImagePicker(WorkflowId Workflow, NodeId Node, string PinName);
