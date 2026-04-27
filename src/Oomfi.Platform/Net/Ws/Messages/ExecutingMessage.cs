namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutingMessage(string Type, string PromptId, string? NodeId)
    : ComfyWsMessage(Type);
