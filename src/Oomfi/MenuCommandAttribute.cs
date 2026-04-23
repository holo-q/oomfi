namespace Oomfi;

/// <summary>
/// Declares a method as a menu-bar command with a slash-separated path
/// (e.g. "File/Quit", "Edit/Undo"). Consumed by the menu manager to build
/// the top menu bar and dispatch ImGui menu clicks.
///
/// Port-phase stub: the router that reflects on this attribute lives in
/// <c>OomfiApp.Menu.cs</c> (TraceMenuAction + the enabled-when helpers).
/// The full binding pass will land when MenuManager is fully ported.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class MenuCommandAttribute(string path) : Attribute
{
    public string  Path        { get; } = path;
    public string? Icon        { get; init; }
    public string? Shortcut    { get; init; }
    public string? EnabledWhen { get; init; }

    /// <summary>
    /// Optional hover hint surfaced next to the menu entry. Parallels
    /// <c>Vibekit.Platform.Menus.MenuAttribute.Tooltip</c> — the two
    /// attributes converge on the same MenuDecoration contract when the
    /// full menu scanner lands. Used today by Dev/Force Crash to explain
    /// the Ctrl+Shift gate on a disabled affordance so the hint stays
    /// readable even while the command is blocked.
    /// </summary>
    public string? Tooltip { get; init; }
}
