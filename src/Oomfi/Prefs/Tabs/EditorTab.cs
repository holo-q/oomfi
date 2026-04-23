namespace Oomfi;

/// <summary>
/// Node editor preferences — live-applied on change.
///
/// The base editor feel belongs to shared vibekit node-editor behavior.
/// oomfi only extends that baseline with workflow-specific drop semantics,
/// so keep those modifiers in a distinct extension lane instead of
/// blending them into the shared node chrome/layout settings.
///
/// Port of Python <c>oomfi.prefs.tabs.editor_tab.EditorTab</c>.
/// </summary>
public sealed class EditorTab : IPrefTab
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.prefs.editor");

    public string TabId    => "editor";
    public string TabIcon  => "diagram-project";
    public string TabLabel => "Editor";

    private readonly EditorPrefs _editor;

    public EditorTab(EditorPrefs editor)
    {
        _editor = editor;
    }

    public IReadOnlyList<PrefTabGroup> PrefGroups() =>
    [
        new PrefTabGroup(PrefTabGroupKind.Standard, GuiStandard),
        new PrefTabGroup(PrefTabGroupKind.Extension, GuiExtensions),
    ];

    public void Gui()
    {
        foreach (var group in PrefGroups()) group.Render();
    }

    /// <summary>
    /// Commit helper that logs transitions — port of Python
    /// <c>_commit_logged_pref_edit</c>. Emits a trace event when the value
    /// actually changed, so the prefs edit plane shows a clean sequence.
    /// </summary>
    private bool CommitLoggedPrefEdit(
        PrefEditResult result,
        object target,
        string attr,
        Func<object?, object?>? transform = null,
        Action? persist = null)
    {
        // TODO[integration]: reflection-free getter/setter is pending —
        // uses commit_pref_edit semantics via PrefEditor.
        var prev = PrefEditor.GetAttr(target, attr);
        if (!PrefEditor.CommitPrefEdit(result, target, attr, transform, persist))
            return false;
        var curr = PrefEditor.GetAttr(target, attr);
        if (!Equals(curr, prev))
        {
            _trace.TraceTransition("prefs.editor.edit",
                from: prev?.ToString() ?? "null", to: curr?.ToString() ?? "null");
        }
        return true;
    }

    private void GuiStandard()
    {
        var prefs    = _editor;
        var defaults = new EditorPrefs();

        if (PrefEditor.BeginTable("editor_standard", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();

            PrefEditor.Section("Grid");
            CommitLoggedPrefEdit(PrefEditor.RowCheckbox("Snap to Grid",
                prefs.SnapToGrid, defaults.SnapToGrid, "ed_snap",
                tip: "Snap nodes to grid"), prefs, nameof(prefs.SnapToGrid));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Grid Size",
                prefs.GridSize, defaults.GridSize, "ed_grid",
                speed: 1f, vmin: 4f, vmax: 64f, fmt: "%.0f",
                tip: "Grid spacing in pixels"), prefs, nameof(prefs.GridSize));

            PrefEditor.Section("Appearance");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Link Thickness",
                prefs.LinkThickness, defaults.LinkThickness, "ed_link",
                speed: 0.1f, vmin: 0.5f, vmax: 5f, fmt: "%.1f",
                tip: "Connection line width"), prefs, nameof(prefs.LinkThickness));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Rounding",
                prefs.NodeRounding, defaults.NodeRounding, "ed_round",
                speed: 0.5f, vmin: 0f, vmax: 20f, fmt: "%.1f",
                tip: "Corner rounding radius"), prefs, nameof(prefs.NodeRounding));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Border Width",
                prefs.NodeBorderWidth, defaults.NodeBorderWidth, "ed_border_w",
                speed: 0.1f, vmin: 0f, vmax: 8f, fmt: "%.1f",
                tip: "Node border stroke thickness"), prefs, nameof(prefs.NodeBorderWidth));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Selection Outline Width",
                prefs.NodeSelectionOutlineWidth, defaults.NodeSelectionOutlineWidth, "ed_sel_outline_w",
                speed: 0.1f, vmin: 0f, vmax: 12f, fmt: "%.1f",
                tip: "Selected-node ring thickness"), prefs, nameof(prefs.NodeSelectionOutlineWidth));

            PrefEditor.Section("Node Layout");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Padding X",
                    prefs.NodePaddingX, defaults.NodePaddingX, "ed_pad_x",
                    speed: 0.5f, vmin: 0f, vmax: 64f, fmt: "%.1f",
                    tip: "Inner left/right margin between node border and content"),
                prefs, nameof(prefs.NodePaddingX));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Padding Y",
                    prefs.NodePaddingY, defaults.NodePaddingY, "ed_pad_y",
                    speed: 0.5f, vmin: 0f, vmax: 64f, fmt: "%.1f",
                    tip: "Inner top/bottom margin between node border and content"),
                prefs, nameof(prefs.NodePaddingY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Item Spacing X",
                    prefs.NodeItemSpacingX, defaults.NodeItemSpacingX, "ed_item_sp_x",
                    speed: 0.5f, vmin: 0f, vmax: 40f, fmt: "%.1f",
                    tip: "Horizontal spacing between inline items inside nodes"),
                prefs, nameof(prefs.NodeItemSpacingX));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Item Spacing Y",
                    prefs.NodeItemSpacingY, defaults.NodeItemSpacingY, "ed_item_sp_y",
                    speed: 0.5f, vmin: 0f, vmax: 40f, fmt: "%.1f",
                    tip: "Vertical spacing between rows inside nodes"),
                prefs, nameof(prefs.NodeItemSpacingY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Column Spacing",
                    prefs.NodeColumnSpacing, defaults.NodeColumnSpacing, "ed_col_sp",
                    speed: 0.5f, vmin: 0f, vmax: 120f, fmt: "%.1f",
                    tip: "Gap between input and output pin columns"),
                prefs, nameof(prefs.NodeColumnSpacing));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Pin Radius",
                prefs.PinRadius, defaults.PinRadius, "ed_pin_r",
                speed: 0.25f, vmin: 1f, vmax: 20f, fmt: "%.1f",
                tip: "Pin marker circle radius"), prefs, nameof(prefs.PinRadius));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Pin Label Spacing",
                prefs.PinSpacing, defaults.PinSpacing, "ed_pin_sp",
                speed: 0.25f, vmin: 0f, vmax: 20f, fmt: "%.1f",
                tip: "Gap between pin marker and label text"), prefs, nameof(prefs.PinSpacing));

            PrefEditor.Section("Header Layout");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Title Y",
                    prefs.NodeHeaderTitleOffsetY, defaults.NodeHeaderTitleOffsetY, "ed_hdr_y",
                    speed: 0.25f, vmin: -10f, vmax: 20f, fmt: "%.1f",
                    tip: "Vertical offset for node title text inside the header"),
                prefs, nameof(prefs.NodeHeaderTitleOffsetY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Body Gap",
                    prefs.NodeHeaderBodySpacing, defaults.NodeHeaderBodySpacing, "ed_hdr_gap",
                    speed: 0.25f, vmin: 0f, vmax: 20f, fmt: "%.1f",
                    tip: "Gap below header before first body row"),
                prefs, nameof(prefs.NodeHeaderBodySpacing));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Bottom Extra",
                    prefs.NodeHeaderBottomPadding, defaults.NodeHeaderBottomPadding, "ed_hdr_pad_b",
                    speed: 0.25f, vmin: 0f, vmax: 20f, fmt: "%.1f",
                    tip: "Extra bottom header padding added on top of Node Padding Y"),
                prefs, nameof(prefs.NodeHeaderBottomPadding));

            PrefEditor.Section("Features");
            CommitLoggedPrefEdit(PrefEditor.RowCheckbox("Minimap",
                prefs.Minimap, defaults.Minimap, "ed_minimap",
                tip: "Show navigation minimap"), prefs, nameof(prefs.Minimap));

            PrefEditor.Section("Canvas Input");
            // TODO[integration]: CANVAS_PAN_BUTTON_BINDING_VALUES / _LABELS
            // + row_toggle_set live in Vibekit.Canvas. Wiring pending.
            //
            // self._commit_logged_pref_edit(
            //     PrefEditor.RowToggleSet(
            //         'Pan Drag Buttons',
            //         prefs.canvas_mouse.pan_button_bindings, ...),
            //     prefs, nameof(prefs.CanvasMouse),
            //     transform: bindings => new CanvasMousePrefs { PanButtonBindings = bindings.ToArray() });

            PrefEditor.EndTable();
        }
    }

    private void GuiExtensions()
    {
        var      prefs          = _editor;
        var      defaults       = new EditorPrefs();
        string[] modifierLabels = ["None", "Shift", "Ctrl", "Alt"];
        string[] modifierValues = ["none", "shift", "ctrl", "alt"];

        if (PrefEditor.BeginTable("editor_extensions", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Drag & Drop");

            // The three drop modifiers are indexed into the shared
            // modifier-label list — `row_combo` returns an index which is
            // then mapped back to the modifier string via transform.
            int CurrentIndex(string value, int fallback) =>
                Array.IndexOf(modifierValues, value) is var i && i >= 0 ? i : fallback;

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "New Tab Modifier",
                    CurrentIndex(prefs.DropNewTabModifier, 1),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropNewTabModifier),
                    "ed_drop_new_tab_modifier",
                    tip: "Holding this modifier while dropping files opens into a new workflow tab."),
                prefs, nameof(prefs.DropNewTabModifier),
                transform: idx => modifierValues[(int)idx!]);

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "Force Media Modifier",
                    CurrentIndex(prefs.DropForceMediaModifier, 3),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropForceMediaModifier),
                    "ed_drop_force_media_modifier",
                    tip: "When an image also carries workflow metadata, this modifier prefers media-input behavior."),
                prefs, nameof(prefs.DropForceMediaModifier),
                transform: idx => modifierValues[(int)idx!]);

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "Force Workflow Modifier",
                    CurrentIndex(prefs.DropForceWorkflowModifier, 2),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropForceWorkflowModifier),
                    "ed_drop_force_workflow_modifier",
                    tip: "When available, this modifier prefers workflow import over media-input behavior."),
                prefs, nameof(prefs.DropForceWorkflowModifier),
                transform: idx => modifierValues[(int)idx!]);

            PrefEditor.EndTable();
        }
    }
}
