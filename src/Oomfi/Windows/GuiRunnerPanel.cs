namespace Oomfi;

/// <summary>
/// Runner panel — pure render of the execution control surface.
///
/// Mirrors the shape of ComfyUI's floating Actionbar (ComfyActionbar.vue +
/// ComfyRunButton.vue): a split Run button with a mode dropdown, a batch
/// count spinner, an Interrupt button, and an active-jobs chip, stacked
/// over two inline progress rails. Hosts (<see cref="RunnerWindow"/>,
/// <see cref="RunnerGizmo"/>) pass a live AppNet + a
/// per-frame ServerExecutionView snapshot so the same function is reused
/// across both surfaces.
///
/// Run modes (stored on the server as <c>run_mode</c>):
///   - MANUAL          — classic "click to queue once". Button label "Run".
///   - ON_CHANGE       — auto-queues whenever the workflow mutates.
///                       Button label "Run (On Change)", step-forward icon.
///   - INSTANT_IDLE    — idle half of the instant-run toggle. Button label
///                       "Run (Instant)", fast-forward icon.
///   - INSTANT_RUNNING — active half: auto-requeues right after each
///                       completion. Button becomes a Stop affordance.
///
/// The panel stays pure ImGui emission. Hosts can choose a compact
/// presentation for narrow strips, and can either render the full panel or
/// compose the action row / progress rails separately inside a shared strip.
/// </summary>
public static class GuiRunnerPanel
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.runner.panel");

    // Stacked inline bars, matching the 3px bars in ComfyUI's QueueInlineProgress.
    private const float InlineBarHeight = 3.0f;

    // Muted text alpha for chips. Theme-derived so light/dark both stay readable.
    private const float ChipTextAlpha       = 0.72f;
    private const float ChipTextActiveAlpha = 0.95f;

    // Width of the small chevron half of the split button.
    private const float DropdownChevronWidth = 22.0f;

    // Visual width of the batch count spinner's numeric field.
    private const float BatchInputWidth = 40.0f;

    private const string IconPlay        = "\uf04b";
    private const string IconForwardStep = "\uf051";
    private const string IconForwardFast = "\uf050";
    private const string IconStop        = "\uf04d";
    private const string IconXmark       = "\uf00d";
    private const string IconCaretDown   = "\uf0d7";

    /// <summary>Emit the runner control row + inline progress bars.</summary>
    public static void Gui(AppNet server, ServerExecutionView view, bool compact = false, bool showProgress = true)
    {
        GuiToolbarSection(server, view, compact);
        if (showProgress) GuiProgressStrip(view);
    }

    /// <summary>Emit the horizontal Runner section for a shared toolbar strip.</summary>
    public static void GuiToolbarSection(AppNet server, ServerExecutionView view, bool compact = false)
    {
        GuiActionRow(server, view, compact);
    }

    /// <summary>Emit the inline progress rails beneath the action row.</summary>
    public static void GuiProgressStrip(ServerExecutionView view)
    {
        if (!ProgressVisible(view)) return;
        GuiProgressBars(view);
    }

    /// <summary>Whether the runner progress strip has any live signal worth drawing.</summary>
    public static bool ProgressVisible(ServerExecutionView view)
    {
        return ExecutionProgress.IsVisible(view);
    }

    private static void GuiActionRow(AppNet server, ServerExecutionView view, bool compact)
    {
        GuiRunSplitButton(server, view, compact);
        ImGui.SameLine();
        GuiBatchSpinner(server, view);
        ImGui.SameLine();
        GuiInterruptButton(server, view, compact);
        ImGui.SameLine();
        GuiActiveChip(view, compact);
    }

    private static void GuiRunSplitButton(AppNet server, ServerExecutionView view, bool compact)
    {
        var mode = view.RunMode;
        var (icon, label) = RunButtonFace(mode);
        var canQueue     = view.Connected && server.WorkspaceHasWorkflow();
        var primaryLabel = compact ? icon : $"{icon}  {label}";

        ImGui.BeginDisabled(!canQueue && mode != RunMode.InstantRunning);
        if (ImGui.Button(primaryLabel))
        {
            _trace.TraceEvent(
                "runner.run.clicked",
                $"mode={mode} connected={view.Connected} can_queue={canQueue} batch_count={view.BatchCount}");
            FirePrimaryAction(server, mode);
        }
        ImGui.EndDisabled();
        if (!canQueue && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(QueueDisabledReason(server, view));

        ImGui.SameLine(0.0f, 0.0f);
        var popupId = "##runner_mode_popup";
        if (ImGui.Button($"{IconCaretDown}##runner_mode", new Vec2(DropdownChevronWidth, 0.0f)))
        {
            _trace.TraceEvent("runner.mode.popup.opened", $"mode={view.RunMode}");
            ImGui.OpenPopup(popupId);
        }

        if (ImGui.BeginPopup(popupId))
        {
            GuiModePopup(server, view);
            ImGui.EndPopup();
        }
    }

    private static void GuiModePopup(AppNet server, ServerExecutionView view)
    {
        var current    = view.RunMode;
        var normalized = current == RunMode.InstantRunning ? RunMode.InstantIdle : current;

        GuiModeMenuItem(server, normalized, RunMode.Manual, IconPlay, "Run");
        GuiModeMenuItem(server, normalized, RunMode.OnChange, IconForwardStep, "Run (On Change)");
        GuiModeMenuItem(server, normalized, RunMode.InstantIdle, IconForwardFast, "Run (Instant)");
    }

    private static void GuiModeMenuItem(
        AppNet server,
        RunMode normalized,
        RunMode mode,
        string icon,
        string label)
    {
        var selected = normalized == mode;
        if (!ImGui.MenuItem($"{icon}  {label}", "", selected)) return;
        _trace.TraceEvent("runner.mode.selected", $"mode={mode}");
        server.RunMode = mode;
    }

    private static void FirePrimaryAction(AppNet server, RunMode mode)
    {
        if (mode == RunMode.InstantRunning)
        {
            server.RunMode = RunMode.InstantIdle;
            return;
        }

        if (mode == RunMode.InstantIdle)
        {
            server.RunMode = RunMode.InstantRunning;
            server.Queue.QueuePrompt();
            return;
        }

        server.Queue.QueuePrompt();
    }

    private static (string Icon, string Label) RunButtonFace(RunMode mode)
    {
        return mode switch
        {
            RunMode.Manual      => (IconPlay, "Run"),
            RunMode.OnChange    => (IconForwardStep, "Run (On Change)"),
            RunMode.InstantIdle => (IconForwardFast, "Run (Instant)"),
            _                   => (IconStop, "Stop"),
        };
    }

    private static void GuiBatchSpinner(AppNet server, ServerExecutionView view)
    {
        var batch = view.BatchCount;

        ImGui.PushID("##runner_batch");
        ImGui.BeginDisabled(batch <= 1);
        if (ImGui.SmallButton("-"))
        {
            var nextBatch = Math.Max(1, batch / 2);
            _trace.TraceEvent(
                "runner.batch.clicked",
                $"direction=decrement from_count={batch} to_count={nextBatch}");
            server.BatchCount = nextBatch;
        }
        ImGui.EndDisabled();

        ImGui.SameLine(0.0f, 2.0f);
        ImGui.SetNextItemWidth(BatchInputWidth);
        var newValue = batch;
        if (ImGui.InputInt("##value", ref newValue, 0, 0))
        {
            _trace.TraceEvent(
                "runner.batch.changed",
                $"from_count={batch} to_count={newValue}");
            server.BatchCount = newValue;
        }

        ImGui.SameLine(0.0f, 2.0f);
        ImGui.BeginDisabled(batch >= QueueController.BatchCountLimit);
        if (ImGui.SmallButton("+"))
        {
            var nextBatch = Math.Min(QueueController.BatchCountLimit, Math.Max(2, batch * 2));
            _trace.TraceEvent(
                "runner.batch.clicked",
                $"direction=increment from_count={batch} to_count={nextBatch}");
            server.BatchCount = nextBatch;
        }
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    private static void GuiInterruptButton(AppNet server, ServerExecutionView view, bool compact)
    {
        var enabled = view.Executing || view.ActiveCount > 0;
        ImGui.BeginDisabled(!enabled);
        var label = compact ? IconXmark : $"{IconXmark}  Cancel";
        if (ImGui.Button(label))
        {
            _trace.TraceEvent(
                "runner.interrupt.clicked",
                $"executing={view.Executing} active_count={view.ActiveCount}");
            server.Interrupt();
        }
        ImGui.EndDisabled();
    }

    private static void GuiActiveChip(ServerExecutionView view, bool compact)
    {
        var count = view.ActiveCount;
        if (count <= 0) return;

        var text        = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        var alphaFactor = count > 0 ? ChipTextActiveAlpha : ChipTextAlpha;
        var label       = compact ? count.ToString() : $"{count} active";
        ImGui.TextColored(new Vec4(text.X, text.Y, text.Z, text.W * alphaFactor), label);
    }

    private static void GuiProgressBars(ServerExecutionView view)
    {
        var total   = TotalProgress(view);
        var current = view.Executing ? (float)view.Progress : 0.0f;

        ImGui.ProgressBar(total, new Vec2(-1.0f, InlineBarHeight), "");
        ImGui.ProgressBar(current, new Vec2(-1.0f, InlineBarHeight), "");
    }

    private static float TotalProgress(ServerExecutionView view)
    {
        if (!view.Executing) return 0.0f;
        var visited = Math.Max(1, view.ExecutedCount + view.CachedCount + (view.NodeId is not null ? 1 : 0));
        var done    = view.ExecutedCount + view.CachedCount + view.Progress;
        return Math.Max(0.0f, Math.Min(1.0f, (float)(done / visited)));
    }

    private static string QueueDisabledReason(AppNet server, ServerExecutionView view)
    {
        if (!view.Connected) return "Not connected to ComfyUI";
        if (!server.WorkspaceHasWorkflow()) return "No workflow loaded";
        return "Queue prompt unavailable";
    }
}
