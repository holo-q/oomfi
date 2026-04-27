namespace Oomfi.Platform.Net.Client;

/// <summary>
/// Server availability as observed by heartbeat + websocket transport.
///
/// oomfi used to treat "HttpClient exists" as connected. That is the wrong
/// abstraction: the app shell needs to know whether the ComfyUI server is
/// actually alive, whether it just dropped, and whether the client is actively
/// retrying. ComfyUI's frontend exposes this as explicit reconnect semantics
/// plus a lightweight status heartbeat; we mirror that here so app state can
/// react immediately on both drop and recovery.
/// Port of <c>client/comfy_client.py:ServerConnectionState</c>.
/// </summary>
public enum ServerConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting
}

/// <summary>Human-readable tag (matches the Python StrEnum values).</summary>
public static class ServerConnectionStateExtensions
{
    public static string AsTag(this ServerConnectionState s) => s switch
    {
        ServerConnectionState.Disconnected => "disconnected",
        ServerConnectionState.Connecting   => "connecting",
        ServerConnectionState.Connected    => "connected",
        ServerConnectionState.Reconnecting => "reconnecting",
        var _                              => s.ToString().ToLowerInvariant()
    };
}
