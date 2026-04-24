// TextureStore — GUI-thread texture staging for live previews and workflow
// outputs. The live instance is owned here on the app because it's fed
// asynchronously by AppNet and drained every frame from OnGui.
//
// NodeImageStore (LoadImage previews, upload picker, gallery-drop routing)
// used to live here too — it now belongs to ComfyNodeRenderer, which binds
// to the app-constructed instance via ComfyNodeRenderer.BindImages. Drains
// reach it through _nodeRenderer.DrainImages / DrainImageDialogs so the app
// shell no longer forwards image-picker operations.
//
// The IComfyRenderHost output-history methods (LatestOutputForNode,
// RevealOutputEntry) stay here because they reach into _outputHistory and
// _workspace — collaborators that live outside the render delegate.
namespace Oomfi;

public partial class OomfiApp {
    private TextureStore _textures;

    public ComfyRenderImage? LatestOutputForNode(string nodeId) {
        OutputEntry? entry = _outputHistory?.LatestOutputForNode(_workspace?.ActiveId, nodeId);
        return entry is null
            ? null
            : new ComfyRenderImage(
                entry,
                entry.Width,
                entry.Height,
                entry.Filename,
                (IntPtr)entry.TextureId);
    }

    public void RevealOutputEntry(ComfyRenderImage output, string target) {
        if (output.Source is OutputEntry entry)
            _workspace?.RevealOutputEntry(entry, target);
    }
}
