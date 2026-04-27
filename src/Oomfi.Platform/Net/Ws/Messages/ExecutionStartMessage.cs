namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutionStartMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
