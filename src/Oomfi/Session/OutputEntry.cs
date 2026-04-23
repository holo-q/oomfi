namespace Oomfi;

/// <summary>
/// One preview/result image already uploaded to a renderer texture.
///
/// Direct port of Python <c>oomfi.session.output_entry.OutputEntry</c>
/// (mutable <c>@dataclass(slots=True)</c>).
/// </summary>
public sealed class OutputEntry
{
    public string   ID          { get; set; } = NewEntryId();
    public string   WorkflowId  { get; set; } = string.Empty;
    public string?  PromptId    { get; set; }
    public string?  NodeId      { get; set; }
    public int      Ordinal     { get; set; }
    public int      TextureId   { get; set; }
    public int      Width       { get; set; }
    public int      Height      { get; set; }
    public string   Filename    { get; set; } = string.Empty;
    public byte[]?  ImageBytes  { get; set; }
    public double   CreatedAt   { get; set; } = UnixNow();

    private static string NewEntryId() => Guid.NewGuid().ToString("N").Substring(0, 10);
    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
