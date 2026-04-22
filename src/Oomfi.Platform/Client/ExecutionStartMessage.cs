namespace Oomfi.Platform;

public sealed record ExecutionStartMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
