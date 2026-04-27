using Vibekit.Core.Render;

// ImageArtifactStore — GUI-thread image staging for live previews and
// workflow artifacts. The live instance is owned here on the app because it's
// fed asynchronously by ComfyNet media events and drained every frame from
// OnGui.
//
// NodeImageStore (LoadImage previews, upload picker, gallery-drop routing)
// used to live here too — it now belongs to ComfyNodeRenderer, where it can
// use the concrete node editor and texture manager directly. Drains reach it
// through _nodeRenderer.DrainImages / DrainImageDialogs so the app shell no
// longer forwards image-picker operations.
//
// The IComfyRenderHost artifact-history methods (GetLatestArtifact,
// RevealOutputEntry) stay here because they reach into workspace-owned
// workflow artifact state that lives outside the node renderer. Artifact history
// is still protocol/media keyed, so NodeKey crosses to NodeId only at lookup.
namespace Oomfi;

public partial class OomfiApp
{
    private ImageArtifactStore _imageArtifacts;

    public TextureRef? GetArtifactTexture(ArtifactId artifact) => _imageArtifacts.GetArtifactTexture(artifact);

    public TextureRef? GetLivePreviewTexture(PromptId prompt) => _imageArtifacts.GetLivePreviewTexture(prompt);

    public ComfyRenderImage? GetLatestArtifact(NodeKey node)
    {
        WorkflowId? workflow = ActiveWorkflow;
        if (workflow is null) return null;

        ImageArtifact? entry = workspace.GetLatestArtifact(workflow, NodeId.From(node));
        nint textureId = entry is null
            ? 0
            : GetArtifactTexture(entry.artifact)?.ImGuiId ?? 0;
        return entry is null
            ? null
            : new ComfyRenderImage(
                entry,
                entry.width,
                entry.height,
                entry.filename,
                textureId);
    }

    public void RevealOutputEntry(ComfyRenderImage output, string target)
    {
        if (output.Source is ImageArtifact entry)
            workspace?.RevealArtifact(entry, target);
    }
}
