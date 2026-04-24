namespace Oomfi;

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
    public const string NodeToolsPanelIcon  = ""; // FA_WRENCH
    public const string NodeToolsPanelLabel = "Node Tools";

    /// <summary>Render the stable host label for node-tools surfaces.</summary>
    public static void GuiTitle(bool subdued = true)
    {
        string label = $"{NodeToolsPanelIcon}  {NodeToolsPanelLabel}";
        if (subdued) ImGui.TextDisabled(label);
        else ImGui.Text(label);
    }

    /// <summary>Render the node-tools controls row inside an inline or strip host.</summary>
    public static void GuiPanel(object? widget, bool paletteVisible, Action<bool> onPaletteToggle)
    {
        bool pal = paletteVisible;
        if (ImGui.Checkbox("Palette", ref pal)) onPaletteToggle(pal);

        ImGui.SameLine();
        ImGui.BeginDisabled(widget is null);
        // TODO[integration]: NodeEditorWidget.NavigateToContent() (W9)
        if (ImGui.Button("Fit") && widget is not null)
        { /* widget.NavigateToContent(); */
        }
        ImGui.EndDisabled();
    }

    /// <summary>Compose the shared nodes top-toolbar strip from reusable sections.</summary>
    public static void GuiTopToolbarStrip(
        object? widget,
        bool paletteVisible,
        Action<bool> onPaletteToggle,
        object? server = null,
        object? view = null,
        bool compact = false,
        bool showProgress = true,
        bool showNodeTools = true)
    {
        bool hasNodeTools = showNodeTools;
        bool hasRunner    = server is not null && view is not null;
        if (!hasNodeTools && !hasRunner) return;

        if (hasNodeTools) GuiPanel(widget, paletteVisible, onPaletteToggle);

        // TODO[integration]: gui_runner_toolbar_section + gui_runner_progress_strip
    }
}
