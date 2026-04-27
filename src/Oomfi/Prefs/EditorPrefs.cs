using Vibekit.Canvas.Core;

namespace Oomfi.Prefs;

/// <summary>
/// Node-editor preferences. Port of Python <c>oomfi.prefs.editor_prefs.EditorPrefs</c>.
///
/// Oomfi extends the shared vibekit node-editor feel with workflow-specific
/// drop semantics (the three <c>Drop*Modifier</c> strings). Those modifier
/// strings are kept as strings here to match the Python domain; they are
/// converted to the actual key lookup by <see cref="AppDndHandlers"/>.
/// </summary>
public sealed class EditorPrefs : Vibekit.Platform.Storage.Prefs
{
    // CanvasMousePrefs is a record with a required PanButtons positional
    // param — Python's `canvas_mouse: CanvasMousePrefs = field(default_factory=CanvasMousePrefs)`
    // parallels the vibekit record's Default (pan on RMB). Using the
    // Default singleton keeps this identical to CanvasMousePrefs()'s
    // Python no-arg behavior.
    //
    // Demoted to field: it's a data holder (the record is replaced
    // wholesale when the user reconfigures pan buttons), not a
    // control lever. SectionSerializer PascalCases the JSON key so
    // existing saved prefs keep loading under the historical
    // <c>"CanvasMouse"</c> key.
    public CanvasMousePrefs canvasMouse = CanvasMousePrefs.Default;

    public bool  SnapToGrid                { get; set; }
    public float GridSize                  { get; set; } = 16f;
    public bool  Minimap                   { get; set; } = true;
    public float LinkThickness             { get; set; } = 2f;
    public float NodeRounding              { get; set; } = 8f;
    public float NodeBorderWidth           { get; set; } = 1f;
    public float NodeSelectionOutlineWidth { get; set; } = 5f;
    public float NodePaddingX              { get; set; } = 8f;
    public float NodePaddingY              { get; set; } = 8f;
    public float NodeItemSpacingX          { get; set; } = 8f;
    public float NodeItemSpacingY          { get; set; } = 4f;
    public float NodeColumnSpacing         { get; set; } = 40f;
    public float PinRadius                 { get; set; } = 5f;
    public float PinSpacing                { get; set; } = 2f;
    public float NodeHeaderTitleOffsetY    { get; set; } = 2f;
    public float NodeHeaderBodySpacing     { get; set; } = 4f;
    public float NodeHeaderBottomPadding   { get; set; }

    /// <summary>Drop modifier: open into new tab. Default "shift".</summary>
    public string DropNewTabModifier { get; set; } = "shift";

    /// <summary>Drop modifier: treat image as media input even if it carries workflow metadata. Default "alt".</summary>
    public string DropForceMediaModifier { get; set; } = "alt";

    /// <summary>Drop modifier: prefer workflow import over media-input. Default "ctrl".</summary>
    public string DropForceWorkflowModifier { get; set; } = "ctrl";
}
