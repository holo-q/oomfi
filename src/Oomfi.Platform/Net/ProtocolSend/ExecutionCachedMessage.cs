namespace Oomfi.Platform;

public sealed record ExecutionCachedMessage(string Type, string PromptId, IReadOnlyList<string> Nodes)
    : ComfyWsMessage(Type);
