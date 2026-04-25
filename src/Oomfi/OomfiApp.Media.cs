// WorkflowOutputImages — GUI-thread image staging for live previews and
// workflow outputs. The live instance is owned here on the app because it's
// fed asynchronously by ComfyNet media events and drained every frame from
// OnGui.
//
// NodeImageStore (LoadImage previews, upload picker, gallery-drop routing)
// used to live here too — it now belongs to ComfyNodeRenderer, which binds
// to the app-constructed instance via ComfyNodeRenderer.BindImages. Drains
// reach it through _nodeRenderer.DrainImages / DrainImageDialogs so the app
// shell no longer forwards image-picker operations.
//
// The IComfyRenderHost output-history methods (LatestOutputForNode,
// RevealOutputEntry) stay here because they reach into workspace-owned
// workflow output state that lives outside the render delegate.
namespace Oomfi;

public partial class OomfiApp {
    private WorkflowOutputImages _outputImages;

    public ComfyRenderImage? LatestOutputForNode(string nodeId) {
        WorkflowId? workflow = ActiveWorkflow;
        if (workflow is null) return null;

        NodeOutput? entry = workspace.GetLatestOutput(workflow, NodeId.From(nodeId));
        return entry is null
            ? null
            : new ComfyRenderImage(
                entry,
                entry.width,
                entry.height,
                entry.filename,
                entry.texture?.ImGuiId ?? 0);
    }

    public void RevealOutputEntry(ComfyRenderImage output, string target) {
        if (output.Source is NodeOutput entry)
            workspace?.RevealOutputEntry(entry, target);
    }
}
