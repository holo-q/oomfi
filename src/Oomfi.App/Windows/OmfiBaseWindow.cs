using Vibekit.Abstractions;

namespace Oomfi.App;

/// <summary>
/// Oomfi-local shim mirroring the Python <c>BaseWindow</c> ergonomics
/// (constructor taking (app, title), <c>GuiInside</c> override).
///
/// TODO[integration]: Once the Vibekit.Core / Vibekit.Platform BaseWindow
/// duplicate is reconciled, oomfi windows should inherit directly from
/// <see cref="Vibekit.Platform.Windows.BaseWindow"/>, and this shim can
/// be deleted. We re-export the shim under the name <c>BaseWindow</c>
/// through <c>GlobalUsings.cs</c> so port code reads identical to Python.
/// </summary>
public abstract class OmfiBaseWindow : Vibekit.Core.BaseWindow
{
    public string WindowName { get; }
    protected object AppObj { get; }

    public override string Id => WindowName;
    public override string Title => WindowName;

    protected OmfiBaseWindow(object app, string windowName)
    {
        AppObj = app;
        WindowName = windowName;
    }

    /// <summary>
    /// Python's <c>gui_inside()</c> — emitted between the host's Begin/End
    /// sandwich. The integration pass will bridge this to the Platform
    /// BaseWindow's own <c>GuiInside</c> override point.
    /// </summary>
    public abstract void GuiInside();

    public override void Draw(IAppContext ctx)
    {
        _ = ctx;
        // TODO[integration]: wrap with ImGui.Begin/End once this window joins
        // the real host lifecycle. For now, the integration pass reroutes
        // draws through Platform's BaseWindow.GuiWindow.
        GuiInside();
    }
}
