using Oomfi.Chrome;
using Oomfi.Platform.Net;
using Oomfi.Platform.Net.Runs;

namespace Oomfi.Windows;

/// <summary>
/// Runner panel — instance render of the execution control surface.
///
/// Mirrors the shape of ComfyUI's floating Actionbar (ComfyActionbar.vue +
/// ComfyRunButton.vue): a split Run button with a mode dropdown, a batch
/// count spinner, an Interrupt button, and an active-jobs chip, stacked
/// over two inline progress rails. Hosts (<see cref="RunnerWindow"/>,
/// <see cref="RunnerGizmo"/>) hold one live <see cref="ComfyNet"/> and the
/// panel reads the current execution facts from that net actor each frame.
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
public sealed class RunnerGUI
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.runner.panel");
    private readonly        ComfyNet    _net;

    // Stacked inline bars, matching the 3px bars in ComfyUI's QueueInlineProgress.
    private const float INLINE_BAR_HEIGHT = 3.0f;

    // Muted text alpha for chips. Theme-derived so light/dark both stay readable.
    private const float CHIP_TEXT_ALPHA       = 0.72f;
    private const float CHIP_TEXT_ACTIVE_ALPHA = 0.95f;

    // Width of the small chevron half of the split button.
    private const float DROPDOWN_CHEVRON_WIDTH = 22.0f;

    // Visual width of the batch count spinner's numeric field.
    private const float BATCH_INPUT_WIDTH = 40.0f;

    private const string ICON_PLAY        = "\uf04b";
    private const string ICON_FORWARD_STEP = "\uf051";
    private const string ICON_FORWARD_FAST = "\uf050";
    private const string ICON_STOP        = "\uf04d";
    private const string ICON_XMARK       = "\uf00d";
    private const string ICON_CARET_DOWN   = "\uf0d7";

    public RunnerGUI(ComfyNet net)
    {
        _net = net;
    }

    /// <summary>Emit the runner control row + inline progress bars.</summary>
    public void GUI(bool compact = false, bool showProgress = true)
    {
        GUI_ToolbarSection(compact);
        if (showProgress)
            GUI_ProgressStrip();
    }

    /// <summary>Emit the horizontal Runner section for a shared toolbar strip.</summary>
    public void GUI_ToolbarSection(bool compact = false) => GUI_ActionRow(compact);

    /// <summary>Emit the inline progress rails beneath the action row.</summary>
    public void GUI_ProgressStrip()
    {
        if (!ProgressVisible()) return;
        GUI_ProgressBars();
    }

    /// <summary>Whether the runner progress strip has any live signal worth drawing.</summary>
    public bool ProgressVisible() => ExecutionProgress.IsVisible(_net);

    private void GUI_ActionRow(bool compact)
    {
        GUI_RunSplitButton(compact);
        ig.SameLine();
        GUI_BatchSpinner();
        ig.SameLine();
        GUI_InterruptButton(compact);
        ig.SameLine();
        GUI_ActiveChip(compact);
    }

    private void GUI_RunSplitButton(bool compact)
    {
        RunMode mode = _net.RunMode;
        (string icon, string label) = RunButtonFace(mode);
        bool canQueue     = _net.Connected && _net.WorkspaceHasWorkflow();
        string primaryLabel = compact ? icon : $"{icon}  {label}";

        ig.BeginDisabled(!canQueue && mode != RunMode.InstantRunning);
        if (ig.Button(primaryLabel))
        {
            _log.TraceEvent(
                "runner.run.clicked",
                $"mode={mode} connected={_net.Connected} can_queue={canQueue} batch_count={_net.BatchCount}");
            FirePrimaryAction(mode);
        }
        ig.EndDisabled();
        if (!canQueue && ig.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ig.SetTooltip(QueueDisabledReason());

        ig.SameLine(0.0f, 0.0f);
        string popupId = "##runner_mode_popup";
        if (ig.Button($"{ICON_CARET_DOWN}##runner_mode", new Vec2(DROPDOWN_CHEVRON_WIDTH, 0.0f)))
        {
            _log.TraceEvent("runner.mode.popup.opened", $"mode={_net.RunMode}");
            ig.OpenPopup(popupId);
        }

        if (ig.BeginPopup(popupId))
        {
            GUI_ModePopu();
            ig.EndPopup();
        }
    }

    private void GUI_ModePopu()
    {
        RunMode current    = _net.RunMode;
        RunMode normalized = current == RunMode.InstantRunning ? RunMode.InstantIdle : current;

        GUI_ModeMenuItem(normalized, RunMode.Manual, ICON_PLAY, "Run");
        GUI_ModeMenuItem(normalized, RunMode.OnChange, ICON_FORWARD_STEP, "Run (On Change)");
        GUI_ModeMenuItem(normalized, RunMode.InstantIdle, ICON_FORWARD_FAST, "Run (Instant)");
    }

    private void GUI_ModeMenuItem(
        RunMode normalized,
        RunMode mode,
        string icon,
        string label)
    {
        bool selected = normalized == mode;
        if (!ig.MenuItem($"{icon}  {label}", "", selected)) return;
        _log.TraceEvent("runner.mode.selected", $"mode={mode}");
        _net.RunMode = mode;
    }

    private void FirePrimaryAction(RunMode mode)
    {
        if (mode == RunMode.InstantRunning)
        {
            _net.RunMode = RunMode.InstantIdle;
            return;
        }

        if (mode == RunMode.InstantIdle)
        {
            _net.RunMode = RunMode.InstantRunning;
            _net.QueuePrompt();
            return;
        }

        _net.QueuePrompt();
    }

    private static (string Icon, string Label) RunButtonFace(RunMode mode)
    {
        return mode switch
        {
            RunMode.Manual      => (ICON_PLAY, "Run"),
            RunMode.OnChange    => (ICON_FORWARD_STEP, "Run (On Change)"),
            RunMode.InstantIdle => (ICON_FORWARD_FAST, "Run (Instant)"),
            var _               => (ICON_STOP, "Stop")
        };
    }

    private void GUI_BatchSpinner()
    {
        int batch = _net.BatchCount;

        ig.PushID("##runner_batch");
        ig.BeginDisabled(batch <= 1);
        if (ig.SmallButton("-"))
        {
            int nextBatch = Math.Max(1, batch / 2);
            _log.TraceEvent(
                "runner.batch.clicked",
                $"direction=decrement from_count={batch} to_count={nextBatch}");
            _net.BatchCount = nextBatch;
        }
        ig.EndDisabled();

        ig.SameLine(0.0f, 2.0f);
        ig.SetNextItemWidth(BATCH_INPUT_WIDTH);
        int newValue = batch;
        if (ig.InputInt("##value", ref newValue, 0, 0))
        {
            _log.TraceEvent(
                "runner.batch.changed",
                $"from_count={batch} to_count={newValue}");
            _net.BatchCount = newValue;
        }

        ig.SameLine(0.0f, 2.0f);
        ig.BeginDisabled(batch >= QueueController.BATCH_COUNT_LIMIT);
        if (ig.SmallButton("+"))
        {
            int nextBatch = Math.Min(QueueController.BATCH_COUNT_LIMIT, Math.Max(2, batch * 2));
            _log.TraceEvent(
                "runner.batch.clicked",
                $"direction=increment from_count={batch} to_count={nextBatch}");
            _net.BatchCount = nextBatch;
        }
        ig.EndDisabled();
        ig.PopID();
    }

    private void GUI_InterruptButton(bool compact)
    {
        bool enabled = _net.Executing || _net.ActiveCount > 0;
        ig.BeginDisabled(!enabled);
        string label = compact ? ICON_XMARK : $"{ICON_XMARK}  Cancel";
        if (ig.Button(label))
        {
            _log.TraceEvent(
                "runner.interrupt.clicked",
                $"executing={_net.Executing} active_count={_net.ActiveCount}");
            _net.Interrupt();
        }
        ig.EndDisabled();
    }

    private void GUI_ActiveChip(bool compact)
    {
        int count = _net.ActiveCount;
        if (count <= 0) return;

        Vec4 text        = ig.GetStyle().Colors[(int)ImGuiCol.Text];
        float     alphaFactor = count > 0 ? CHIP_TEXT_ACTIVE_ALPHA : CHIP_TEXT_ALPHA;
        string     label       = compact ? count.ToString() : $"{count} active";
        ig.TextColored(new Vec4(text.X, text.Y, text.Z, text.W * alphaFactor), label);
    }

    private void GUI_ProgressBars()
    {
        float total   = TotalProgress();
        float current = _net.Executing ? (float)_net.Progress : 0.0f;

        ig.ProgressBar(total, new Vec2(-1.0f, INLINE_BAR_HEIGHT), "");
        ig.ProgressBar(current, new Vec2(-1.0f, INLINE_BAR_HEIGHT), "");
    }

    private float TotalProgress()
    {
        if (!_net.Executing) return 0.0f;
        int visited = Math.Max(1, _net.ExecutedCount + _net.CachedCount + (_net.NodeId is not null ? 1 : 0));
        double done    = _net.ExecutedCount + _net.CachedCount + _net.Progress;
        return Math.Max(0.0f, Math.Min(1.0f, (float)(done / visited)));
    }

    private string QueueDisabledReason()
    {
        if (!_net.Connected) return "Not connected to ComfyUI";
        if (!_net.WorkspaceHasWorkflow()) return "No workflow loaded";
        return "Queue prompt unavailable";
    }
}
