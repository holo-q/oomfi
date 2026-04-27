using System.Text.Json.Nodes;

namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record UnknownWsMessage(string Type, JsonObject Payload)
    : ComfyWsMessage(Type);
