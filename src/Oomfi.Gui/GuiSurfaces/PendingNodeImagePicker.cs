namespace Oomfi.Gui.GuiSurfaces;

/// <summary>Deferred native file picker request targeted at one node pin.</summary>
public sealed record PendingNodeImagePicker(string WorkflowId, string NodeId, string PinName);
