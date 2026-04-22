namespace Oomfi.Client.Net;

/// <summary>
/// Push notifications to the user (toast-style).
///
/// Python counterpart: <c>imgui_vibekit.widgets.chrome.notifier.Notifier</c>.
/// This interface stub is referenced from QueueController/ModelCatalog as an
/// integration seam -- the real Notifier lives in Vibekit.Chrome (ported by a
/// sibling worker). We keep an interface here so Oomfi.Client.Net can be
/// compiled and used independently of the GUI stack.
///
/// TODO[integration]: once Vibekit.Chrome.Notifier lands, either drop this
/// interface in favour of a direct reference, or have the real Notifier
/// implement <see cref="INotifier"/> for decoupling.
/// </summary>
public interface INotifier
{
    void Push(string message, double duration = 3.0);
}
