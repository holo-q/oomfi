// Media custody actors + the IComfyRenderHost image surface.
//
// TextureStore owns GUI-thread texture uploads for prompts and outputs;
// NodeImageStore owns LoadImage-node picker state. Both are bound in
// OnSetup but drained per-frame by OomfiApp.OnGui.
//
// The image methods on IComfyRenderHost live here because they're trivial
// delegations into these two actors — the render delegate is the only
// caller, so the adapter cost is near zero.
namespace Oomfi;

public partial class OomfiApp {
    private TextureStore   _textures;
    private NodeImageStore _nodeImages;

    public NodeImageStore? NodeImages => _nodeImages;

    public void AssignGalleryEntry(string nodeId, string pinName, int dragId) =>
        _nodeImages?.AssignGalleryEntry(nodeId, pinName, dragId);

    public void OpenNodeImagePicker(string nodeId, string pinName) =>
        _nodeImages?.OpenPicker(nodeId, pinName);

    public ComfyRenderImage? PreviewNodeImage(string imagePath, string folderType) {
        NodeImagePreview? preview = _nodeImages?.Preview(imagePath, folderType);
        return preview is null
            ? null
            : new ComfyRenderImage(
                preview,
                preview.Width,
                preview.Height,
                preview.ImagePath,
                (IntPtr)preview.TextureId);
    }

    public void RequestNodeImagePreview(string imagePath, string folderType) =>
        _nodeImages?.RequestPreview(imagePath, folderType);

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
