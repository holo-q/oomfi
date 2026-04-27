using Oomfi.Windows;

namespace Oomfi.Chrome;

/// <summary>
/// Node-tools panel — the node-editor's ancillary controls.
///
/// Pairs with the Runner: where Runner owns the run/queue affordances, this
/// panel owns node-canvas-local actions (toggle palette sidebar, frame the
/// canvas on content). Queue Prompt deliberately lives in the Runner, not
/// here, so the two panels don't compete for the same slot.
///
/// Same compositional shape as the Runner: a single pure render function
/// with two hosts — <see cref="NodeEditorWindow"/> can render it above the
/// canvas as an inline toolbar row, and the shared nodes top toolbar can
/// compose it into the floating strip when tools_layout == 'floating'.
/// </summary>
public static class NodeToolsGui
{
    public const string NODE_TOOLS_PANEL_ICON  = ""; // FA_WRENCH
    public const string NODE_TOOLS_PANEL_LABEL = "Node Tools";

    /// <summary>Render the stable host label for node-tools surfaces.</summary>
    public static void GuiTitle(bool subdued = true)
    {
        string label = $"{NODE_TOOLS_PANEL_ICON}  {NODE_TOOLS_PANEL_LABEL}";
        if (subdued) ig.TextDisabled(label);
        else ig.Text(label);
    }

    /// <summary>Render the node-tools controls row inside an inline or strip host.</summary>
    public static void GuiPanel(object? widget, bool paletteVisible, Action<bool> onPaletteToggle)
    {
        bool pal = paletteVisible;
        if (ig.Checkbox("Palette", ref pal)) onPaletteToggle(pal);

        ig.SameLine();
        ig.BeginDisabled(widget is null);
        // TODO[integration]: NodeEditorWidget.NavigateToContent() (W9)
        if (ig.Button("Fit") && widget is not null)
        { /* widget.NavigateToContent(); */
        }
        ig.EndDisabled();
    }

    /// <summary>Compose the shared nodes top-toolbar strip from reusable sections.</summary>
    public static void GuiTopToolbarStrip(
        object? widget,
        bool paletteVisible,
        Action<bool> onPaletteToggle,
        RunnerGUI? runner = null,
        bool compact = false,
        bool showProgress = true,
        bool showNodeTools = true)
    {
        bool hasNodeTools = showNodeTools;
        bool hasRunner    = runner is not null;
        if (!hasNodeTools && !hasRunner) return;

        if (hasNodeTools) GuiPanel(widget, paletteVisible, onPaletteToggle);

        if (runner is null) return;
        if (hasNodeTools) ig.SameLine();
        runner.GUI_ToolbarSection(compact);
        if (showProgress) runner.GUI_ProgressStrip();
    }
}
