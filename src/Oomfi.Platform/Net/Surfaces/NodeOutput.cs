namespace Oomfi;

/// <summary>
/// One preview/result image already uploaded to a renderer texture.
/// </summary>
public sealed class NodeOutput
{
    public string  id         = NewEntryId();
    public string  workflowID = string.Empty;
    public string? promptID;
    public string? nodeID; // TODO can we create index structs like NodeID, which would simplify the identifier names, clarify the types, and increase safety considerably
    public int     ordinal;
    public int     width;
    public int     height;
    public string  filename = string.Empty;
    public byte[]? imageBytes;
    public int     textureID;
    public double  createdAt = UnixNow();

    private static string NewEntryId() => Guid.NewGuid().ToString("N").Substring(0, 10);
    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
