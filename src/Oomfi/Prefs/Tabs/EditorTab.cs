namespace Oomfi.Prefs.Tabs;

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
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.prefs.editor");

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
        new(PrefTabGroupKind.Standard, GuiStandard),
        new(PrefTabGroupKind.Extension, GuiExtensions)
    ];

    public void Gui()
    {
        foreach (PrefTabGroup group in PrefGroups()) group.Render();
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
        object? prev = PrefEditor.GetAttr(target, attr);
        if (!PrefEditor.CommitPrefEdit(result, target, attr, transform, persist))
            return false;
        object? curr = PrefEditor.GetAttr(target, attr);
        if (!Equals(curr, prev))
        {
            _log.TraceTransition("prefs.editor.edit",
                prev?.ToString() ?? "null", curr?.ToString() ?? "null");
        }
        return true;
    }

    private void GuiStandard()
    {
        EditorPrefs prefs    = _editor;
        EditorPrefs defaults = new();

        if (PrefEditor.BeginTable("editor_standard", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();

            PrefEditor.Section("Grid");
            CommitLoggedPrefEdit(PrefEditor.RowCheckbox("Snap to Grid",
                prefs.SnapToGrid, defaults.SnapToGrid, "ed_snap",
                "Snap nodes to grid"), prefs, nameof(prefs.SnapToGrid));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Grid Size",
                prefs.GridSize, defaults.GridSize, "ed_grid",
                1f, 4f, 64f, "%.0f",
                "Grid spacing in pixels"), prefs, nameof(prefs.GridSize));

            PrefEditor.Section("Appearance");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Link Thickness",
                prefs.LinkThickness, defaults.LinkThickness, "ed_link",
                0.1f, 0.5f, 5f, "%.1f",
                "Connection line width"), prefs, nameof(prefs.LinkThickness));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Rounding",
                prefs.NodeRounding, defaults.NodeRounding, "ed_round",
                0.5f, 0f, 20f, "%.1f",
                "Corner rounding radius"), prefs, nameof(prefs.NodeRounding));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Border Width",
                prefs.NodeBorderWidth, defaults.NodeBorderWidth, "ed_border_w",
                0.1f, 0f, 8f, "%.1f",
                "Node border stroke thickness"), prefs, nameof(prefs.NodeBorderWidth));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Selection Outline Width",
                prefs.NodeSelectionOutlineWidth, defaults.NodeSelectionOutlineWidth, "ed_sel_outline_w",
                0.1f, 0f, 12f, "%.1f",
                "Selected-node ring thickness"), prefs, nameof(prefs.NodeSelectionOutlineWidth));

            PrefEditor.Section("Node Layout");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Padding X",
                    prefs.NodePaddingX, defaults.NodePaddingX, "ed_pad_x",
                    0.5f, 0f, 64f, "%.1f",
                    "Inner left/right margin between node border and content"),
                prefs, nameof(prefs.NodePaddingX));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Node Padding Y",
                    prefs.NodePaddingY, defaults.NodePaddingY, "ed_pad_y",
                    0.5f, 0f, 64f, "%.1f",
                    "Inner top/bottom margin between node border and content"),
                prefs, nameof(prefs.NodePaddingY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Item Spacing X",
                    prefs.NodeItemSpacingX, defaults.NodeItemSpacingX, "ed_item_sp_x",
                    0.5f, 0f, 40f, "%.1f",
                    "Horizontal spacing between inline items inside nodes"),
                prefs, nameof(prefs.NodeItemSpacingX));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Item Spacing Y",
                    prefs.NodeItemSpacingY, defaults.NodeItemSpacingY, "ed_item_sp_y",
                    0.5f, 0f, 40f, "%.1f",
                    "Vertical spacing between rows inside nodes"),
                prefs, nameof(prefs.NodeItemSpacingY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Column Spacing",
                    prefs.NodeColumnSpacing, defaults.NodeColumnSpacing, "ed_col_sp",
                    0.5f, 0f, 120f, "%.1f",
                    "Gap between input and output pin columns"),
                prefs, nameof(prefs.NodeColumnSpacing));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Pin Radius",
                prefs.PinRadius, defaults.PinRadius, "ed_pin_r",
                0.25f, 1f, 20f, "%.1f",
                "Pin marker circle radius"), prefs, nameof(prefs.PinRadius));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Pin Label Spacing",
                prefs.PinSpacing, defaults.PinSpacing, "ed_pin_sp",
                0.25f, 0f, 20f, "%.1f",
                "Gap between pin marker and label text"), prefs, nameof(prefs.PinSpacing));

            PrefEditor.Section("Header Layout");
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Title Y",
                    prefs.NodeHeaderTitleOffsetY, defaults.NodeHeaderTitleOffsetY, "ed_hdr_y",
                    0.25f, -10f, 20f, "%.1f",
                    "Vertical offset for node title text inside the header"),
                prefs, nameof(prefs.NodeHeaderTitleOffsetY));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Body Gap",
                    prefs.NodeHeaderBodySpacing, defaults.NodeHeaderBodySpacing, "ed_hdr_gap",
                    0.25f, 0f, 20f, "%.1f",
                    "Gap below header before first body row"),
                prefs, nameof(prefs.NodeHeaderBodySpacing));
            CommitLoggedPrefEdit(PrefEditor.RowFloat("Header Bottom Extra",
                    prefs.NodeHeaderBottomPadding, defaults.NodeHeaderBottomPadding, "ed_hdr_pad_b",
                    0.25f, 0f, 20f, "%.1f",
                    "Extra bottom header padding added on top of Node Padding Y"),
                prefs, nameof(prefs.NodeHeaderBottomPadding));

            PrefEditor.Section("Features");
            CommitLoggedPrefEdit(PrefEditor.RowCheckbox("Minimap",
                prefs.Minimap, defaults.Minimap, "ed_minimap",
                "Show navigation minimap"), prefs, nameof(prefs.Minimap));

            PrefEditor.Section("Canvas Input");
            // TODO[integration]: CANVAS_PAN_BUTTON_BINDING_VALUES / _LABELS
            // + row_toggle_set live in Vibekit.Widgets.Canvas. Wiring pending.
            //
            // self._commit_logged_pref_edit(
            //     PrefEditor.RowToggleSet(
            //         'Pan Drag Buttons',
            //         prefs.canvas_mouse.pan_button_bindings, ...),
            //     prefs, nameof(prefs.canvasMouse),
            //     transform: bindings => new CanvasMousePrefs { PanButtonBindings = bindings.ToArray() });

            PrefEditor.EndTable();
        }
    }

    private void GuiExtensions()
    {
        EditorPrefs prefs          = _editor;
        EditorPrefs defaults       = new();
        string[]    modifierLabels = ["None", "Shift", "Ctrl", "Alt"];
        string[]    modifierValues = ["none", "shift", "ctrl", "alt"];

        if (PrefEditor.BeginTable("editor_extensions", 2, PrefEditor.PrefsTableFlags))
        {
            PrefEditor.SetupPrefsTable();
            PrefEditor.Section("Drag & Drop");

            // The three drop modifiers are indexed into the shared
            // modifier-label list — `row_combo` returns an index which is
            // then mapped back to the modifier string via transform.
            int CurrentIndex(string value, int fallback)
            {
                return Array.IndexOf(modifierValues, value) is var i && i >= 0 ? i : fallback;
            }

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "New Tab Modifier",
                    CurrentIndex(prefs.DropNewTabModifier, 1),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropNewTabModifier),
                    "ed_drop_new_tab_modifier",
                    "Holding this modifier while dropping files opens into a new workflow tab."),
                prefs, nameof(prefs.DropNewTabModifier),
                idx => modifierValues[(int)idx!]);

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "Force Media Modifier",
                    CurrentIndex(prefs.DropForceMediaModifier, 3),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropForceMediaModifier),
                    "ed_drop_force_media_modifier",
                    "When an image also carries workflow metadata, this modifier prefers media-input behavior."),
                prefs, nameof(prefs.DropForceMediaModifier),
                idx => modifierValues[(int)idx!]);

            CommitLoggedPrefEdit(
                PrefEditor.RowCombo(
                    "Force Workflow Modifier",
                    CurrentIndex(prefs.DropForceWorkflowModifier, 2),
                    modifierLabels,
                    Array.IndexOf(modifierValues, defaults.DropForceWorkflowModifier),
                    "ed_drop_force_workflow_modifier",
                    "When available, this modifier prefers workflow import over media-input behavior."),
                prefs, nameof(prefs.DropForceWorkflowModifier),
                idx => modifierValues[(int)idx!]);

            PrefEditor.EndTable();
        }
    }
}
