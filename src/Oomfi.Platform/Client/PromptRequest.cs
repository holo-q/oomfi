namespace Oomfi.Platform;

/// <summary>
/// Payload for <c>POST /prompt</c>.
///
/// The prompt dict maps node id strings to their class_type + inputs.
/// ClientId is optional -- if set, the server sends WS events scoped
/// to this client.
/// Port of <c>client/prompt_request.py:PromptRequest</c>.
/// </summary>
public sealed class PromptRequest
{
    public Dictionary<string, object?> Prompt    { get; set; } = new();
    public string                      ClientId  { get; set; } = "";
    public Dictionary<string, object?> ExtraData { get; set; } = new();

    public Dictionary<string, object?> ToDict()
    {
        var d                                               = new Dictionary<string, object?> { ["prompt"] = Prompt };
        if (!string.IsNullOrEmpty(ClientId)) d["client_id"] = ClientId;
        if (ExtraData.Count > 0) d["extra_data"]            = ExtraData;
        return d;
    }
}
