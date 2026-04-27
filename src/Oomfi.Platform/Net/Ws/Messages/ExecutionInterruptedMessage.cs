namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutionInterruptedMessage(string Type, string PromptId)
    : ComfyWsMessage(Type);
