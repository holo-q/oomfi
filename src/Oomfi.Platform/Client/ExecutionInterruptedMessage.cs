namespace Oomfi.Platform;

public sealed record ExecutionInterruptedMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
