using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;
using Oomfi.Platform.Render;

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
// Renderer/window media verbs stay here when they need app-owned texture reads
// or window routing. Node-local artifact lookup belongs at the renderer /
// workspace boundary, not on OomfiApp.
namespace Oomfi;

public partial class OomfiApp
{
    private ImageArtifactStore _imageArtifacts;

    public TextureRef? GetArtifactTexture(ArtifactId artifact) => _imageArtifacts.GetArtifactTexture(artifact);

    public TextureRef? GetLivePreviewTexture(PromptId prompt) => _imageArtifacts.GetLivePreviewTexture(prompt);

    public bool RevealArtifactEntry(ComfyRenderImage image, string target)
    {
        if (image.Source is not ImageArtifact entry) return false;
        return RevealArtifactEntry(entry, target);
    }

    public bool RevealArtifactEntry(ImageArtifact entry, string target)
    {
        bool revealed = workspace.RevealArtifact(entry, target);
        if (revealed) OpenRevealTarget(target);
        return revealed;
    }

    public bool RevealPrompt(PromptId prompt, string target = "bench")
    {
        bool revealed = workspace.RevealPrompt(prompt, target);
        if (revealed) OpenRevealTarget(target);
        return revealed;
    }

    private void OpenRevealTarget(string target)
    {
        if (target == "preview")
            OpenWindow(preview);
        else if (target == "history")
            OpenWindow(history);
        else
            OpenWindow(bench);
    }
}
