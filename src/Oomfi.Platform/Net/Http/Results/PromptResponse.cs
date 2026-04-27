namespace Oomfi.Platform.Net.Http.Results;

/// <summary>
/// Response from <c>POST /prompt</c>.
///
/// On success: PromptId is set, NodeErrors is empty.
/// On validation failure: PromptId may be empty, NodeErrors populated.
/// Port of <c>client/prompt_response.py:PromptResponse</c>.
/// </summary>
public sealed class PromptResponse
{
    public string                      PromptId   { get; set; } = "";
    public int                         Number     { get; set; }
    public Dictionary<string, object?> NodeErrors { get; set; } = new();
    public string?                     Error      { get; set; }

    public static PromptResponse FromRaw(IReadOnlyDictionary<string, object?> data) =>
        new()
        {
            PromptId = data.TryGetValue("prompt_id", out object? p) && p is string ps ? ps : "",
            Number   = data.TryGetValue("number", out object? n) && n is int ni ? ni : 0,
            NodeErrors = data.TryGetValue("node_errors", out object? ne)
                         && ne is IReadOnlyDictionary<string, object?> ned
                ? new Dictionary<string, object?>(ned)
                : new Dictionary<string, object?>(),
            Error = data.TryGetValue("error", out object? e) ? e as string : null
        };
}
