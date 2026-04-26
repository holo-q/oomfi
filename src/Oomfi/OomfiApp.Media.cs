using Vibekit.Core.Render;

// WorkflowOutputImages — GUI-thread image staging for live previews and
// workflow outputs. The live instance is owned here on the app because it's
// fed asynchronously by ComfyNet media events and drained every frame from
// OnGui.
//
// NodeImageStore (LoadImage previews, upload picker, gallery-drop routing)
// used to live here too — it now belongs to ComfyNodeRenderer, where it can
// use the concrete node editor and texture manager directly. Drains reach it
// through _nodeRenderer.DrainImages / DrainImageDialogs so the app shell no
// longer forwards image-picker operations.
//
// The IComfyRenderHost output-history methods (LatestOutputForNode,
// RevealOutputEntry) stay here because they reach into workspace-owned
// workflow output state that lives outside the node renderer. Output history
// is still protocol/media keyed, so NodeKey crosses to NodeId only at lookup.
namespace Oomfi;

public partial class OomfiApp {
    private WorkflowOutputImages _outputImages;

    public TextureRef? GetOutputTexture(OutputId output) => _outputImages.GetOutputTexture(output);

    public TextureRef? GetLivePreviewTexture(PromptId prompt) => _outputImages.GetLivePreviewTexture(prompt);

    public ComfyRenderImage? LatestOutputForNode(NodeKey node) {
        WorkflowId? workflow = ActiveWorkflow;
        if (workflow is null) return null;

        NodeOutput? entry = workspace.GetLatestOutput(workflow, NodeId.From(node));
        nint textureId = entry is null
            ? 0
            : GetOutputTexture(entry.output)?.ImGuiId ?? 0;
        return entry is null
            ? null
            : new ComfyRenderImage(
                entry,
                entry.width,
                entry.height,
                entry.filename,
                textureId);
    }

    public void RevealOutputEntry(ComfyRenderImage output, string target) {
        if (output.Source is NodeOutput entry)
            workspace?.RevealOutputEntry(entry, target);
    }
}
