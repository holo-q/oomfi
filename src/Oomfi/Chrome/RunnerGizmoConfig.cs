namespace Oomfi.Chrome;

/// <summary>
/// Typed schema for <see cref="RunnerGizmo"/>'s persisted state.
///
/// The base <c>Gizmo.GetConfig()</c> contract stays <c>Dictionary&lt;string, object&gt;</c>
/// so GizmoManager can round-trip every gizmo through the same JSON bag, but
/// each concrete gizmo owns a typed record that documents its schema and —
/// critically — lets the dictionary keys be derived from <c>nameof(...)</c>
/// so renames propagate via refactor tooling instead of silently desyncing.
///
/// Defaults mirror the field initializers on <see cref="RunnerGizmo"/> so a
/// freshly constructed record round-trips to the same runtime state as the
/// gizmo before any user interaction.
///
/// NOTE: Migrating keys from snake_case (<c>"compact"</c>, <c>"show_progress"</c>)
/// to PascalCase via <c>nameof</c> means existing persisted prefs silently
/// reset to defaults on next load. Acceptable — prefs regen quickly.
/// </summary>
public sealed record RunnerGizmoConfig
{
    public bool Compact      { get; init; } = false;
    public bool ShowProgress { get; init; } = true;
}
