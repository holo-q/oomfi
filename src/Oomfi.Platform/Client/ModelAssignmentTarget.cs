namespace Oomfi.Platform;

/// <summary>
/// Pin-level assignment target for the model browser.
/// Port of <c>client/model_assignment_target.py:ModelAssignmentTarget</c>.
/// </summary>
public sealed record ModelAssignmentTarget(
    string NodeId,
    string NodeLabel,
    string PinName,
    string CurrentValue,
    string? FolderHint = null);
