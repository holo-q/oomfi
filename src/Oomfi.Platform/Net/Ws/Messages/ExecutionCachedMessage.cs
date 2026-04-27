namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutionCachedMessage(string Type, string PromptId, IReadOnlyList<string> Nodes)
    : ComfyWsMessage(Type);
