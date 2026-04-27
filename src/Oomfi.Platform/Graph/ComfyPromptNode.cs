using System.Text.Json.Nodes;

namespace Oomfi.Platform.Graph;

public sealed record ComfyPromptNode(
    string ClassType,
    Dictionary<string, ComfyValue> Inputs,
    string? Title = null,
    JsonObject? Flags = null);
