using System.Text.Json.Nodes;

namespace Oomfi.Platform;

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
