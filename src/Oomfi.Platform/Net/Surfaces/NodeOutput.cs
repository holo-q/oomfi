using Vibekit.Core.Render;

namespace Oomfi;

/// <summary>
/// One preview/result image already uploaded to a renderer texture.
/// </summary>
public sealed class NodeOutput : IDisposable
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
    public TextureRef? texture;
    public double     createdAt = UnixNow();

    private static double UnixNow() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    public void Dispose()
    {
        texture?.Dispose();
        texture = null;
    }
}
