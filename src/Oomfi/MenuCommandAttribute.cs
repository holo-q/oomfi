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
    public string Path { get; } = path;
    public string? Icon { get; init; }
    public string? Shortcut { get; init; }
    public string? EnabledWhen { get; init; }
}
