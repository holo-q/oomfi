namespace Oomfi.Chrome;

/// <summary>
/// Typed schema for <see cref="QueueGizmo"/>'s persisted state.
///
/// Companion to <see cref="RunnerGizmoConfig"/>: the gizmo's dictionary
/// payload uses <c>nameof(QueueGizmoConfig.MaxPending)</c> as the key so a
/// semantic rename of this property propagates through refactor tooling
/// instead of silently zeroing out user prefs.
///
/// Default matches <see cref="QueueGizmo"/>'s field initializer.
///
/// NOTE: Same snake_case → PascalCase migration caveat as
/// <see cref="RunnerGizmoConfig"/>: existing persisted <c>"max_pending"</c>
/// entries won't match the new <c>"MaxPending"</c> key, so the slider resets
/// to 5 on first load after upgrade.
/// </summary>
public sealed record QueueGizmoConfig
{
    public int MaxPending { get; init; } = 5;
}
