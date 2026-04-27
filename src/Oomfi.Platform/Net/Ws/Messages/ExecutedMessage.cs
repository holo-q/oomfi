using System.Text.Json.Nodes;

namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutedMessage(string Type, string PromptId, string NodeId, JsonObject? Output)
    : ComfyWsMessage(Type);
