namespace Oomfi;

/// <summary>
/// Declares a method as a user-facing command with a slash-separated path
/// (e.g. "File/Quit", "Edit/Undo"). The path places it in the menu tree;
/// the same declaration can also feed the action registry for keybinds and
/// palette rows when an icon is present. Consumed by two source generators:
///
///   * <c>Vibekit.Platform.Menus.Sourcegen</c> — emits
///     <c>RegisterGeneratedMenu</c> into the partial class, wiring the menu
///     tree at compile time.
///   * <c>Vibekit.Platform.Actions.Sourcegen</c> — emits
///     <c>RegisterGeneratedActions</c>, feeding the keybind/palette
///     action-spec registry. Methods with non-empty <c>Path</c> and
///     <c>Icon</c> contribute; methods missing either stay menu-only.
///
/// Zero runtime reflection: both generators match this attribute by short
/// type name during compilation.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class CommandAttribute(string path) : Attribute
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
