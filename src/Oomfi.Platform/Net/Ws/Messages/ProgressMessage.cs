namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ProgressMessage(string Type, string PromptId, string NodeId, int Value, int Max)
    : ComfyWsMessage(Type);
