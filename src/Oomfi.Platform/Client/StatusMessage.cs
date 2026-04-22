namespace Oomfi.Platform;

public sealed record StatusMessage(string Type, ComfyPromptStatusResponse Status)
    : ComfyWsMessage(Type);
