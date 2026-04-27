using ImGuiNET;

using Oomfi.Prefs;

using Vibekit.Platform.Menus;
using Vibekit.Tracing;

// Port of oomfi/app_menu_mixin.py — menu commands + workflow tab strip.
//
// Python uses `@MenuManager.menu('File/Open...', icon=…, enabled=lambda self: …)`
// decorators on instance methods. The C# port uses [MenuCommand] plus the
// Vibekit.Platform.Menus source generator: every decorated method on an
// IMenuProvider partial class emits a BuildGeneratedMenu that MenuManager
// calls during the post-OnSetup scan. Same mental model, typed instead of
// string-keyed, no reflection at runtime.
namespace Oomfi;

public partial class OomfiApp
{
    /// <summary>
    /// Emit one bounded cue per menu-triggered user action. Menu actions
    /// are high-value waypoints in MCP logs because they anchor user intent
    /// before lower layers fan out into server, workspace, and window side
    /// effects.
    /// </summary>
    private void TraceMenuAction(string action, string extra = "")
    {
        _log.TraceEvent(
            "app.menu.action",
            $"action={action} workflow={workspace?.ActiveID ?? ""} " +
            $"connected={net?.IsConnected ?? false}{(extra.Length == 0 ? "" : " " + extra)}");
    }

    // ── Enabled-when predicates used by MenuCommand attributes ───────────

    public bool IsWorkflowActive() => workspace?.Active is not null;
    public bool HasActiveTab() => workspace?.ActiveID is not null;
    public bool IsConnected() => net?.IsConnected ?? false;
    public bool IsDisconnected() => !IsConnected();
    public bool DevUiEnabled() => devUiEnabled;
    public bool CtrlShiftHeld() => ig.GetIO().KeyCtrl && ig.GetIO().KeyShift;

    // ── Bar widget ───────────────────────────────────────────────────────

    /// <summary>
    /// Render the live workflow tab strip in the menu bar. Port of Python
    /// ``_gui_menu_tabs``.
    /// </summary>
    private void GUI_MenuTabs()
    {
        ig.Separator();
        List<(string ID, string Name)> items = workspace.Tabs.Select(t => (t.ID, t.Name)).ToList();
        // TODO[integration]: tab_strip widget. TabStrip.Render(…) isn't in
        // Vibekit.Core.Widgets yet — sibling worker owns the port. When it
        // lands restore:
        //   var clicked = TabStrip.Render("workflows", items,
        //       _workspace.ActiveID ?? "", onClose: _workspace.Close,
        //       onAdd: _workspace.New);
        //   if (clicked is not null) { ...; _workspace.Activate(clicked); }
        _ = items;
    }

    // ── Decorated menu commands ──────────────────────────────────────────
    // MenuManager should own the menu tree; this partial only supplies
    // commands plus the workflow tab strip bar widget.

    [MenuCommand("File/Open...", Icon = "folder-open")]
    public void OpenFile()
    {
        TraceMenuAction("file.open");
        // OpenPicker lives directly on OomfiApp (Workspace.cs) — the WorkflowSessionOps
        // python actor was inlined into the app partial during the port.
        OpenPicker();
    }

    [MenuCommand("File/Save", Icon = "floppy-disk", EnabledWhen = nameof(IsWorkflowActive))]
    public void SaveFile()
    {
        TraceMenuAction("file.save", $"save_path={workspace.LastSavePath ?? ""}");
        // WorkflowTab.Save() owns the routing (SaveAs if no path, else WriteTo).
        // The earlier menu-side branch was a python residue from when file_ops
        // was a separate actor; the tab now owns the lifecycle.
        workspace.Active?.Save();
    }

    [MenuCommand("File/Save As...", Icon = "file-export", EnabledWhen = nameof(IsWorkflowActive))]
    public void SaveAs()
    {
        TraceMenuAction("file.save_as");
        workspace.Active?.SaveAs();
    }

    [MenuCommand("File/New Workflow", Icon = "file-circle-plus")]
    public void NewWorkflow()
    {
        TraceMenuAction("file.new_workflow");
        WorkflowTab? tab = workspace?.AddTab();
        if (tab is not null)
            workspace?.Activate(tab.ID);
    }

    [MenuCommand("File/Close Tab", Icon = "xmark", EnabledWhen = nameof(HasActiveTab))]
    public void CloseTab()
    {
        if (workspace?.ActiveID is { } activeId)
        {
            TraceMenuAction("file.close_tab", $"target={activeId}");
            workspace.Close(activeId);
        }
    }

    [MenuCommand("Workflow/Queue Prompt", Icon = "play", EnabledWhen = nameof(IsWorkflowActive))]
    public void QueuePrompt()
    {
        TraceMenuAction("workflow.queue_prompt");
        net?.QueuePrompt();
    }

    [MenuCommand("Server/Connect", Icon = "plug", EnabledWhen = nameof(IsDisconnected))]
    public void ConnectServer()
    {
        TraceMenuAction("server.connect");
        net?.Connect();
    }

    [MenuCommand("Server/Disconnect", Icon = "plug-circle-xmark", EnabledWhen = nameof(IsConnected))]
    public void DisconnectServer()
    {
        TraceMenuAction("server.disconnect");
        net?.Disconnect();
    }

    // Server/Refresh Panels: deleted. ComfyNet.RefreshPanels was collapsed
    // away in the god-class refactor — connection bootstrap and onConnect
    // resubscription now refresh queue/runner gizmos implicitly, so the
    // explicit menu entry is dead weight.

    [MenuCommand("Server/Free Memory", Icon = "memory", EnabledWhen = nameof(IsConnected))]
    public void FreeMemory()
    {
        TraceMenuAction("server.free_memory");
        net?.FreeMemory();
    }

    [MenuCommand("Server/Clear Server History", Icon = "eraser", EnabledWhen = nameof(IsConnected))]
    public void ClearServerHistory()
    {
        TraceMenuAction("server.clear_history");
        net?.ClearHistory();
    }

    [MenuCommand("Edit/Preferences", Icon = "gear")]
    public void OpenPreferences()
    {
        // Window slots live directly on OomfiApp now (the AppWindowSet wrapper
        // was collapsed). `prefs` is the PreferencesWindow handle.
        if (prefs is { } w)
        {
            TraceMenuAction("edit.open_preferences", "window=Preferences");
            OpenWindow(w);
        }
    }

    [MenuCommand("Edit/Copy Node Info", Icon = "clipboard")]
    public void CopyNodeInfo()
    {
        TraceMenuAction("edit.copy_node_info");
        CopySelectedNodesToClipboard();
    }

    [MenuCommand("Dev/Copy Appearance Preset Literal", Icon = "clipboard")]
    public void CopyAppearancePresetLiteral()
    {
        TraceMenuAction("dev.copy_appearance_preset_literal");
        // Post-merge, the ThemePrefs formatter lives on OmfiThemePrefs itself
        // (static). Was Oomfi.Prefs.ThemePrefs.FormatAsCSharp in the Python
        // layout — the Oomfi.Prefs namespace disappeared with the Gui+Prefs
        // merge, but the static call target is the same type.
        string text = OmfiThemePrefs.FormatAsCSharp(Prefs.Get<OmfiThemePrefs>());
        ig.SetClipboardText(text);
        notifier?.Push("Copied appearance preset literal to clipboard", 2.0);
    }

    [Vibekit.Platform.Keybinds.Shortcut("c-s-r")]
    [MenuCommand(
        "Dev/Hot Reload Notification",
        Icon = "bell",
        EnabledWhen = nameof(DevUiEnabled),
        Tooltip = "Emit the hot-reload breadcrumb without rebuilding the GUI.")]
    public void EmitHotReloadNotification()
    {
        TraceMenuAction("dev.hot_reload_notification");
        NotifyHotReload();
    }

    /// <summary>
    /// Devhost crash-recovery smoke test. The click path is guarded by a
    /// live Ctrl+Shift hold so it cannot fire from a stray hover — the
    /// tooltip explains the gate so the affordance stays discoverable
    /// even while disabled. The raised exception is what we want to
    /// exercise: the devhost banner should format it, the line-gated
    /// stderr echo should suppress the live raw traceback, and the
    /// root-cause-first extractor should anchor on it.
    /// </summary>
    [MenuCommand(
        "Dev/Force Crash",
        Icon = "bomb",
        EnabledWhen = nameof(CtrlShiftHeld),
        Tooltip = "Hold Ctrl+Shift to enable. Raises a deliberate exception to exercise the devhost crash banner, extractor, and auto-restart path.")]
    public void ForceCrash()
    {
        TraceMenuAction("dev.force_crash");
        throw new InvalidOperationException(
            "dev: manual crash requested from Dev/Force Crash menu item");
    }

    [MenuCommand("Edit/Undo", Icon = "rotate-left")]
    public void Undo()
    {
        TraceMenuAction("edit.undo");
        workspace?.Active?.Undo.Undo();
    }

    [MenuCommand("Edit/Redo", Icon = "rotate-right")]
    public void Redo()
    {
        TraceMenuAction("edit.redo");
        workspace?.Active?.Undo.Redo();
    }

    // File/Quit menu binding lives on the real Quit() in OomfiApp.cs —
    // the App+Gui merge collapsed what used to be two classes into one
    // partial, so the shadow is gone. One method, one command, one entry.
}
