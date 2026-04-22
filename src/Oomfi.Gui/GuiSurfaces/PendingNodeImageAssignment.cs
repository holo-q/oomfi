namespace Oomfi.Gui.GuiSurfaces;

/// <summary>
/// Deferred "assign this image to that pin" ticket — held until the bytes
/// are uploaded and the workflow/node are available on the GUI thread.
/// </summary>
public sealed record PendingNodeImageAssignment(
    string WorkflowId,
    string NodeId,
    string PinName,
    string ImagePath,
    byte[] ImageBytes,
    string FolderType = "input");
