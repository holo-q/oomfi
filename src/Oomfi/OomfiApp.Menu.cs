using ImGuiNET;
using Vibekit.Platform.Menus;
using Vibekit.Tracing;

// Port of oomfi/app_menu_mixin.py — menu commands + workflow tab strip.
//
// Python uses `@MenuManager.menu('File/Open...', icon=…, enabled=lambda self: …)`
// decorators on instance methods. The C# equivalent is a method attribute
// (see `MenuCommandAttribute`) that the MenuManager scanner reads by
// reflection — same mental model, typed instead of string-keyed.
//
// TODO[integration]: the real `MenuCommandAttribute` + `MenuManager.ScanObject`
// API is owned by Vibekit.Platform. Until that lands, the methods exist with
// the expected body and the attribute references become real once the
// attribute type is defined in vibekit.
namespace Oomfi;

public partial class OomfiApp
{
    // Class-level default — tracks whether the tab strip bar widget has
    // been registered with MenuManager yet.
    private bool _menuTabsBound;

    /// <summary>
    /// Register the workflow tab strip as a bar-level widget.
    /// MenuManager owns the actual menu tree once it scans the decorated
    /// methods below. The workflow tab strip is the only live bar widget
    /// that is not meaningfully a menu entry, so it registers once as
    /// bar-level content instead of forking a second menu renderer.
    /// </summary>
    public void BindMenuTabs(MenuManager? menuman)
    {
        if (menuman is null || _menuTabsBound) return;
        menuman.RegisterBarWidget(GuiMenuTabs);
        _menuTabsBound = true;
    }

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
            $"action={action} workflow={_workspace?.ActiveId ?? ""} " +
            $"connected={_net?.IsConnected ?? false}{(extra.Length == 0 ? "" : " " + extra)}");
    }

    // ── Decorated menu commands ──────────────────────────────────────────
    // MenuManager should own the menu tree; this partial only supplies
    // commands plus the workflow tab strip bar widget.

    [MenuCommand("File/Open...", Icon = "folder-open")]
    public void OpenFile()
    {
        TraceMenuAction("file.open");
        _fileOps?.OpenPicker();
    }

    [MenuCommand("File/Save", Icon = "floppy-disk", EnabledWhen = nameof(IsWorkflowActive))]
    public void SaveFile()
    {
        TraceMenuAction("file.save",
            $"save_path={_workspace?.LastSavePath ?? ""}");
        _fileOps?.Save();
    }

    [MenuCommand("File/Save As...", Icon = "file-export", EnabledWhen = nameof(IsWorkflowActive))]
    public void SaveAs()
    {
        TraceMenuAction("file.save_as");
        _fileOps?.SaveAs();
    }

    [MenuCommand("File/New Workflow", Icon = "file-circle-plus")]
    public void NewWorkflow()
    {
        TraceMenuAction("file.new_workflow");
        _workspace?.New();
    }

    [MenuCommand("File/Close Tab", Icon = "xmark", EnabledWhen = nameof(HasActiveTab))]
    public void CloseTab()
    {
        if (_workspace?.ActiveId is { } activeId)
        {
            TraceMenuAction("file.close_tab", $"target={activeId}");
            _workspace.Close(activeId);
        }
    }

    [MenuCommand("Workflow/Queue Prompt", Icon = "play", EnabledWhen = nameof(IsWorkflowActive))]
    public void QueuePrompt()
    {
        TraceMenuAction("workflow.queue_prompt");
        _net?.QueuePrompt();
    }

    [MenuCommand("Server/Connect", Icon = "plug", EnabledWhen = nameof(IsDisconnected))]
    public void ConnectServer()
    {
        TraceMenuAction("server.connect");
        _net?.Connect();
    }

    [MenuCommand("Server/Disconnect", Icon = "plug-circle-xmark", EnabledWhen = nameof(IsConnected))]
    public void DisconnectServer()
    {
        TraceMenuAction("server.disconnect");
        _net?.Disconnect();
    }

    [MenuCommand("Server/Refresh Panels", Icon = "rotate", EnabledWhen = nameof(IsConnected))]
    public void RefreshServerPanels()
    {
        TraceMenuAction("server.refresh_panels");
        _net?.RefreshPanels();
    }

    [MenuCommand("Server/Free Memory", Icon = "memory", EnabledWhen = nameof(IsConnected))]
    public void FreeMemory()
    {
        TraceMenuAction("server.free_memory");
        _net?.FreeMemory();
    }

    [MenuCommand("Server/Clear Server History", Icon = "eraser", EnabledWhen = nameof(IsConnected))]
    public void ClearServerHistory()
    {
        TraceMenuAction("server.clear_history");
        _net?.ClearHistory();
    }

    [MenuCommand("Edit/Preferences", Icon = "gear")]
    public void OpenPreferences()
    {
        if (_windowset?.prefs is { } w)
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
        ImGui.SetClipboardText(text);
        _notifier?.Push("Copied appearance preset literal to clipboard", 2.0);
    }

    [Vibekit.Platform.Keybinds.Shortcut("c-s-r"), MenuCommand("Dev/Reload GUI", Icon = "rotate-right", EnabledWhen = nameof(DevUiEnabled))]
    public void ReloadGui()
    {
        TraceMenuAction("dev.reload_gui");
        ApplyGuiHotreload();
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
        _workspace?.Undoable?.Undo();
    }

    [MenuCommand("Edit/Redo", Icon = "rotate-right")]
    public void Redo()
    {
        TraceMenuAction("edit.redo");
        _workspace?.Undoable?.Redo();
    }

    // File/Quit menu binding lives on the real Quit() in OomfiApp.cs —
    // the App+Gui merge collapsed what used to be two classes into one
    // partial, so the shadow is gone. One method, one command, one entry.

    // ── Enabled-when predicates used by MenuCommand attributes ───────────

    public bool IsWorkflowActive() => _workspace?.Workflow is not null;
    public bool HasActiveTab() => _workspace?.ActiveId is not null;
    public bool IsConnected() => _net?.IsConnected ?? false;
    public bool IsDisconnected() => !IsConnected();
    public bool DevUiEnabled() => _devUiEnabled && _hotReloader is not null;
    public bool CtrlShiftHeld() => ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift;

    // ── Bar widget ───────────────────────────────────────────────────────

    /// <summary>
    /// Render the live workflow tab strip in the menu bar. Port of Python
    /// ``_gui_menu_tabs``.
    /// </summary>
    private void GuiMenuTabs()
    {
        if (_workspace is null) return;
        ImGui.Separator();
        List<(string ID, string Name)> items = _workspace.Tabs.Select(t => (ID: t.ID, t.Name)).ToList();
        // TODO[integration]: tab_strip widget. TabStrip.Render(…) isn't in
        // Vibekit.Core.Widgets yet — sibling worker owns the port. When it
        // lands restore:
        //   var clicked = TabStrip.Render("workflows", items,
        //       _workspace.ActiveId ?? "", onClose: _workspace.Close,
        //       onAdd: _workspace.New);
        //   if (clicked is not null) { ...; _workspace.Activate(clicked); }
        _ = items;
    }
}
