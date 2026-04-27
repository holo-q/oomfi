namespace Oomfi.Prefs;

/// <summary>
/// ComfyUI server connection preferences. Port of Python
/// <c>oomfi.prefs.server_config.ServerConfig</c>.
///
/// Mutable dataclass in Python (Prefs base), so mutable class here —
/// sealed-unless-inherited per CONVENTIONS.md. Preferences are reached
/// through <c>Prefs.Get&lt;ServerConfig&gt;()</c> and persisted by
/// vibekit's LocalStore.
/// </summary>
public sealed class ServerConfig : Vibekit.Platform.Storage.Prefs
{
    public string Address     { get; set; } = "127.0.0.1:8188";
    public bool   AutoConnect { get; set; } = true;
}
