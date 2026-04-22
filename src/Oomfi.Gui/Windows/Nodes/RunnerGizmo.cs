namespace Oomfi.Gui.Windows.Nodes;

/// <summary>
/// Nodes top-toolbar gizmo — shared titleless strip above the node canvas.
///
/// The actor is one horizontal host that composes the node-tools section and
/// the Runner section in a single strip. Keep the legacy <c>runner</c> gizmo
/// id for now so the current app-side binding path can keep finding the
/// host without touching OomfiApp in this lane.
///
/// Toolbar strips must respect normal Dear ImGui popup/menu ordering. The
/// host belongs to vibekit so combo boxes and menus can rise above the
/// strip instead of being buried under a local bring-to-front hack.
///
/// Class was named <c>NodesTopToolbarGizmo</c> in Python with a backward
/// compatible alias <c>RunnerGizmo = NodesTopToolbarGizmo</c>. Ported as
/// <see cref="RunnerGizmo"/> since that's the public binding name.
/// </summary>
public class RunnerGizmo
{
    public const string GizmoId = "runner";
    public const string GizmoLabel = "Nodes Top Toolbar";
    private const float RowHeightPx = 34.0f;
    private const float BarStripPx = 12.0f;
    private const float CompactWidthPx = 520.0f;

    private object? _server;                 // TODO[integration]: AppNet (W14)
    private NodeEditorWindow? _editor;
    private bool _compact;
    private bool _showProgress = true;

    public void Bind(object server, NodeEditorWindow? editor = null)
    {
        _server = server;
        if (editor is not null) _editor = editor;
    }

    private bool ShowNodeToolsSection()
    {
        var editor = _editor;
        if (editor is null) return false;
        // TODO[integration]: editor.ToolsLayout() == 'floating'
        return false;
    }

    public bool GuiConfig()
    {
        var changed = false;
        if (ImGui.Checkbox("Compact layout", ref _compact)) changed = true;
        if (ImGui.Checkbox("Show progress rails", ref _showProgress)) changed = true;
        return changed;
    }

    public IReadOnlyDictionary<string, object> GetConfig() => new Dictionary<string, object>
    {
        ["compact"] = _compact,
        ["show_progress"] = _showProgress,
    };

    public void SetConfig(IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue("compact", out var c) && c is bool cb) _compact = cb;
        if (data.TryGetValue("show_progress", out var p) && p is bool pb) _showProgress = pb;
    }

    public void Draw(object ctx)
    {
        // TODO[integration]: floating_toolbar_strip + gui_nodes_top_toolbar_strip
    }
}

/// <summary>Backward-compatible alias from Python (RunnerGizmo == NodesTopToolbarGizmo).</summary>
public sealed class NodesTopToolbarGizmo : RunnerGizmo { }
