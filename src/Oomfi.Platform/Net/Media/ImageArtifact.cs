using Oomfi.Platform.Ids;

namespace Oomfi.Platform.Net.Media;

/// <summary>
/// One durable workflow image artifact metadata record.
///
/// Renderer texture lifetime is owned by <see cref="ImageArtifactStore"/>;
/// this record stays serializable/history-shaped so artifact state can live on
/// workflow tabs without carrying GUI resources.
/// </summary>
public sealed class ImageArtifact
{
    public ArtifactId   artifact = ArtifactId.New();
    public WorkflowId workflow;
    public PromptId?  prompt;
    public NodeId?    node;
    public int        ordinal;
    public int        width;
    public int        height;
    public string     filename = string.Empty;
    public string     subfolder = string.Empty;
    public string     type = "output";
    public double     createdAt = UnixNow();

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
}
