namespace Oomfi.Gui.Windows.Nodes;

/// <summary>
/// Legacy node-tools gizmo shim for the shared nodes top toolbar.
///
/// The visible top strip now belongs to <c>NodesTopToolbarGizmo</c>. Keep
/// this registered only because the current app-side rewire path still
/// binds the live <see cref="NodeEditorWindow"/> handle through the legacy
/// <c>node_tools</c> gizmo id. Once that routing moves to the shared host
/// directly, this shim can disappear.
/// </summary>
public sealed class NodeToolsGizmo
{
    // TODO[integration]: Gizmo base (vibekit/canvas, W1-W11).
    public const string GizmoId = "node_tools";
    public static string GizmoLabel => NodeToolsGui.NodeToolsPanelLabel;
    public static string GizmoIcon => NodeToolsGui.NodeToolsPanelIcon;

    /// <summary>No-op — editor routing now lives on the shared toolbar host.</summary>
    public void Bind(NodeEditorWindow editor) { _ = editor; }

    public object? Measure(object ctx) => null;
    public void Draw(object ctx) { _ = ctx; }
}
