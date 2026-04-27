using Oomfi.Platform.Ids;

using Vibekit.Nodes.Identity;

namespace Oomfi.Platform.Net.Media;

/// <summary>Deferred native file picker request targeted at one node pin.</summary>
public sealed record PendingNodeImagePicker(WorkflowId Workflow, NodeKey Node, string PinName);
