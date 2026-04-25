using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ExecutedMessage(string Type, string PromptId, string NodeId, JsonObject? Output)
    : ComfyWsMessage(Type);
