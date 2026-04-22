using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record UnknownWsMessage(string Type, JsonObject Payload)
    : ComfyWsMessage(Type);
