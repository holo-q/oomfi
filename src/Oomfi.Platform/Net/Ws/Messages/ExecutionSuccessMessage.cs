namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutionSuccessMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
