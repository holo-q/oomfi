namespace Oomfi.Platform;

public sealed record ExecutingMessage(string Type, string PromptId, string? NodeId)
    : ComfyWsMessage(Type);
