// File-drop classification actor.
//
// AppDndHandlers owns the modifier-capture frame loop and per-path routing
// policy (workflow JSON vs workflow-PNG vs media-image) with modifier keys
// letting the user force a classification at drop time. The live instance is
// constructed in OnSetup with its collaborators injected, so the router never
// reaches through the app shell.
//
// Only the field + accessor live here. The AppKit lifecycle hooks that feed
// the router (OnFrameBegin → CaptureModifiers, OnFileDrop → Route) stay in
// OomfiApp.EventHandlers.cs because they are event-handler shaped, not
// DnD-scoped — ClearWorkflowFileState likewise stays in OomfiApp.Workspace.cs
// since it resets both the workflow file-ops and the drop state together.
namespace Oomfi;

public partial class OomfiApp {
    private AppDndHandlers _dnd;

    public AppDndHandlers Dnd =>
        _dnd ?? throw new InvalidOperationException("OomfiApp.Dnd accessed before OnSetup.");
}
