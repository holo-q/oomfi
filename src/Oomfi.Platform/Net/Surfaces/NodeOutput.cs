namespace Oomfi;

/// <summary>
/// One workflow output or transient preview metadata record.
///
/// Renderer texture lifetime is owned by <see cref="Platform.WorkflowOutputImages"/>;
/// this record stays serializable/history-shaped so output state can live on
/// workflow tabs without carrying GUI resources.
/// </summary>
public sealed class NodeOutput
{
    public OutputId   output = OutputId.New();
    public WorkflowId workflow;
    public PromptId?  prompt;
    public NodeId?    node;
    public int        ordinal;
    public int        width;
    public int        height;
    public string     filename = string.Empty;
    public byte[]?    imageBytes;
    public double     createdAt = UnixNow();

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
