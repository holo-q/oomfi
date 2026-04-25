namespace Oomfi.Platform;

public sealed record ExecutionSuccessMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
