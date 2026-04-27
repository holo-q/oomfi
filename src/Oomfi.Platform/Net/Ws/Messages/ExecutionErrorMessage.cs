using System.Text.Json.Nodes;

namespace Oomfi.Platform.Net.Ws.Messages;

public sealed record ExecutionErrorMessage(
    string Type,
    string PromptId,
    string NodeId,
    string NodeType,
    string ExceptionType,
    string ExceptionMessage,
    IReadOnlyList<string> Traceback,
    JsonObject? Extra = null)
    : ComfyWsMessage(Type);
