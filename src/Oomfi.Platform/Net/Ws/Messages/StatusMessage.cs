using Oomfi.Platform.Net.Http.Results;

namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record StatusMessage(string Type, ComfyPromptStatusResponse Status)
    : ComfyWsMessage(Type);
