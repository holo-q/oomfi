using Vibekit.Canvas;

namespace Oomfi;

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
public class RunnerGizmo : Gizmo, IBindableCanvasGizmo
{
    public new const string ID               = "runner";
    private const    string LABEL            = "Nodes Top Toolbar";
    private const    float  ROW_HEIGHT_PX    = 34.0f;
    private const    float  BAR_STRIP_PX     = 12.0f;
    private const    float  COMPACT_WIDTH_PX = 520.0f;

    private ComfyNet?      _server;
    private NodesWindow? _editor;
    private bool         _compact;
    private bool         _showProgress = true;

    public override string      GizmoID        => ID;
    public override string      GizmoLabel     => LABEL;
    public override string      GizmoIcon      => NodeToolsGui.NODE_TOOLS_PANEL_ICON;
    public override GizmoAnchor GizmoAnchor    => GizmoAnchor.TopBar;
    public override bool        DefaultVisible => true;

    public void Bind(object server, NodesWindow? editor = null)
    {
        if (server is ComfyNet appNet) _server = appNet;
        if (editor is not null) _editor      = editor;
    }

    public void Bind(object target)
    {
        if (target is GizmoBindArgs args)
        {
            IReadOnlyList<object> values                                     = args.Values;
            if (values.Count > 0 && values[0] is ComfyNet server) _server      = server;
            if (values.Count > 1 && values[1] is NodesWindow editor) _editor = editor;
            return;
        }

        if (target is ComfyNet appNet) _server = appNet;
    }

    private bool ShowNodeToolsSection()
    {
        NodesWindow? editor = _editor;
        if (editor is null) return false;
        return editor.GetTopToolbarMode() == TopToolbarMode.Floating;
    }

    public override GizmoSize? Measure(GizmoContext ctx)
    {
        ComfyNet? server       = _server;
        bool     hasRunner    = server is not null;
        bool     hasNodeTools = ShowNodeToolsSection();
        if (!hasRunner && !hasNodeTools) return null;

        float width    = MathF.Max(1.0f, ctx.FrameSize.X - ctx.Pad * 2) / MathF.Max(ctx.ScaleX, 1e-6f);
        float heightPx = ROW_HEIGHT_PX;
        if (hasRunner && _showProgress && server is not null &&
            RunnerGUI.ProgressVisible(server.ExecutionView()))
            heightPx += BAR_STRIP_PX;
        return new GizmoSize(width, heightPx / MathF.Max(ctx.ScaleY, 1e-6f));
    }

    public override bool GUI_Config()
    {
        bool changed                                                           = false;
        if (ig.Checkbox("Compact layout", ref _compact)) changed           = true;
        if (ig.Checkbox("Show progress rails", ref _showProgress)) changed = true;
        return changed;
    }

    // Keys derived via nameof(RunnerGizmoConfig.*) so a refactor-tool rename
    // on the config record propagates into the persistence bag atomically.
    public override Dictionary<string, object> GetConfig() =>
        new()
        {
            [nameof(RunnerGizmoConfig.Compact)]      = _compact,
            [nameof(RunnerGizmoConfig.ShowProgress)] = _showProgress
        };

    public override void SetConfig(IReadOnlyDictionary<string, object> data)
    {
        if (data.TryGetValue(nameof(RunnerGizmoConfig.Compact), out object? c) && c is bool cb)
            _compact = cb;
        if (data.TryGetValue(nameof(RunnerGizmoConfig.ShowProgress), out object? p) && p is bool pb)
            _showProgress = pb;
    }

    public override void Draw(GizmoContext ctx)
    {
        ComfyNet?      server        = _server;
        NodesWindow? editor        = _editor;
        bool          showNodeTools = ShowNodeToolsSection();
        if (server is null && !showNodeTools) return;

        float                  widthPx = MathF.Max(64.0f, (ctx.Right - ctx.Left) * ctx.ScaleX);
        bool                  compact = _compact || widthPx < COMPACT_WIDTH_PX;
        ServerExecutionView? view    = server?.ExecutionView();

        using FloatingHostScope opened = FloatingGizmoWindow.OpenFloatingHostWindow(
            $"##nodes_top_toolbar_{GetHashCode()}",
            ctx.ToScreen(ctx.Left, ctx.Top),
            widthPx,
            64.0f,
            null,
            false,
            true);
        if (!opened.Opened) return;

        if (showNodeTools)
        {
            NodeToolsGui.GuiPanel(
                editor?.ActiveWidget,
                editor?.ShowPalette ?? false,
                editor is null ? _ => { } : editor.SetPaletteVisible);
        }

        if (server is not null && view is not null)
        {
            if (showNodeTools) ig.SameLine();
            RunnerGUI.GUI_ToolbarSection(server, view, compact);
            if (_showProgress)
                RunnerGUI.GUI_ProgressStrip(view);
        }
    }
}

/// <summary>Backward-compatible alias from Python (RunnerGizmo == NodesTopToolbarGizmo).</summary>
public sealed class NodesTopToolbarGizmo : RunnerGizmo { }
