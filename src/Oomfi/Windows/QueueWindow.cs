namespace Oomfi;

/// <summary>Execution queue display with task management and server visibility.</summary>
public sealed class QueueWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.queue");

    private static readonly Vec4 colExecuting = new(0.2f, 0.8f, 0.2f, 1.0f);
    private static readonly Vec4 colError     = new(1.0f, 0.3f, 0.3f, 1.0f);

    private readonly ComfyNet              _net;

    private QueueStatus? _pendingQueue;
    private bool         _pollInFlight;
    private double       _lastPollAt;

    /// <summary>Optional callback when the user chooses to reveal a queued prompt's output.</summary>
    public Action<string>? OnRevealPrompt { get; set; }

    public override string  Title => "Queue";
    public override string? Icon  => null;

    public QueueWindow(OomfiApp app, ComfyNet net)
        : base(app)
    {
        this._net     = net;
        _pendingQueue = null;
        _pollInFlight = false;
        _lastPollAt   = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    }

    private void PollQueue(bool force = false)
    {
        if (!_net.IsConnected || _pollInFlight) return;
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (!force && now - _lastPollAt < 1.0) return;
        _pollInFlight = true;
        _lastPollAt   = now;
        _net.RequestQueueSnapshot(AcceptPolledQueue);
    }

    private void AcceptPolledQueue(QueueStatus queueStatus) => _pendingQueue = queueStatus;

    private void DrainQueue()
    {
        if (_pendingQueue is null) return;
        _net.SetStatus(_pendingQueue, _net.systemStats);
        _pendingQueue = null;
        _pollInFlight = false;
    }

    // GUI
    // ----------------------------------------

    public override void GUI_Inside()
    {
        PollQueue();
        DrainQueue();

        GUI_StatusLine(_net);
        ig.Separator();

        if (_net.Executing) GUI_Execution(_net);
        if (_net.LastError is not null) GUI_Error(_net);

        GUI_Queue();
        ig.Separator();
        GUI_Stats(_net);
        GUI_ServerStatus(_net);
        GUI_Controls();
    }

    private static void GUI_StatusLine(ComfyNet net)
    {
        if (net.Reconnecting)
        {
            ig.TextColored(new Vec4(1.0f, 0.75f, 0.2f, 1.0f), "Reconnecting");
        } else if (!net.Connected)
        {
            ig.TextDisabled("Disconnected");
        } else if (net.Executing)
        {
            ig.TextColored(colExecuting, "Executing");
        } else
        {
            ig.Text("Idle");
        }
        ig.SameLine();
        ig.TextDisabled($"Queue: {net.QueueRemaining}");
    }

    private static void GUI_Execution(ComfyNet net)
    {
        string? promptId = net.PromptId;
        if (!string.IsNullOrEmpty(promptId))
        {
            string shortId = promptId.Length > 16 ? $"{promptId[..12]}..." : promptId;
            ig.Text($"Prompt: {shortId}");
        }

        if (!string.IsNullOrEmpty(net.NodeId))
        {
            ig.Text($"Node: {net.NodeId}");
            string overlay = $"{net.ProgressValue}/{net.ProgressMax}";
            ig.ProgressBar((float)net.Progress, new Vec2(-1, 0), overlay);
        }
        ig.Spacing();
    }

    private static void GUI_Error(ComfyNet net)
    {
        RunError? err = net.LastError;
        if (err is null) return;
        ig.Separator();
        ig.TextColored(colError, "Last Error:");
        ig.TextWrapped($"{err.NodeType} ({err.NodeId}): {err.ExceptionMessage}");
    }

    private void GUI_Queue()
    {
        GUI_QueueListening(
            _net.queue.Status,
            OnRevealPrompt,
            promptId => _net.DeleteQueueItems([promptId]));
    }

    private static void GUI_Stats(ComfyNet net) =>
        ig.Text($"Cached: {net.CachedCount}  Executed: {net.ExecutedCount}");

    private static void GUI_ServerStatus(ComfyNet server)
    {
        SystemStats? stats = server.systemStats;
        if (stats is null) return;
        ig.Separator();
        ig.TextDisabled("Server");
        if (!string.IsNullOrEmpty(stats.ComfyuiVersion))
            ig.TextDisabled($"ComfyUI {stats.ComfyuiVersion}");
        if (stats.Devices.Count == 0) return;
        DeviceInfo device   = stats.Devices[0];
        double     totalGib = device.VramTotal != 0 ? device.VramTotal / Math.Pow(1024, 3) : 0.0;
        double     usedGib  = device.VramTotal != 0 ? device.VramUsed / Math.Pow(1024, 3) : 0.0;
        ig.Text($"{device.Name}: {usedGib:F1} / {totalGib:F1} GiB");
    }

    private void GUI_Controls()
    {
        if (ig.Button("Clear Queue") )
            _net.ClearQueue();
        ig.SameLine();
        if (ig.Button("Free Memory") )
            _net.FreeMemory();
        ig.SameLine();
        if (ig.Button("Refresh"))
        {
            _lastPollAt = 0.0;
            PollQueue(true);
        }
    }

    private void GUI_QueueListening(
        QueueStatus? status,
        Action<string>? onReveal,
        Action<string>? onRemove,
        int maxPending = 12,
        string emptyHint = "Queue is empty")
    {
        if (status is null)
        {
            ig.TextDisabled("Fetching queue snapshot...");
            return;
        }

        if (status.Running.Count > 0)
        {
            ig.TextDisabled("Running");
            for (int i = 0; i < status.Running.Count; i++)
            {
                GUI_QueueItems(status.Running[i], true, onReveal, null);
            }
        }

        if (status.Pending.Count > 0)
        {
            if (status.Running.Count > 0) ig.Spacing();
            ig.TextDisabled("Pending");
            int limit = Math.Min(status.Pending.Count, maxPending);
            for (int i = 0; i < limit; i++)
            {
                GUI_QueueItems(status.Pending[i], false, onReveal, onRemove);
            }
        } else if (status.Running.Count == 0)
        {
            ig.TextDisabled(emptyHint);
        }
    }

    private void GUI_QueueItems(
        QueueItem item,
        bool running,
        Action<string>? onReveal,
        Action<string>? onRemove)
    {
        ig.PushID(item.promptId);
        try
        {
            PromptRun? run           = _net.outputs.GetRun(PromptId.From(item.promptId));
            string     workflowLabel = "";
            string     statusText    = running ? "running" : "queued";
            if (run is not null)
            {
                workflowLabel = !string.IsNullOrEmpty(run.workflowLabel)
                    ? run.workflowLabel
                    : _workflowLabel(run.workflow);
                statusText = run.status;
            }

            string promptShort = item.promptId.Length > 12 ? item.promptId[..12] : item.promptId;
            ig.Text($"#{item.number}  {promptShort}");
            if (!string.IsNullOrEmpty(workflowLabel))
            {
                ig.SameLine();
                ig.TextDisabled(workflowLabel);
            }
            ig.SameLine();
            ig.TextDisabled(statusText);

            if (onReveal is not null)
            {
                ig.SameLine();
                if (ig.SmallButton("Show"))
                {
                    _log.TraceEvent("queue.item.reveal.clicked",
                        $"prompt_id={item.promptId} prompt_number={item.number} running={running} " +
                        $"workflow={run?.workflow} status={statusText}");
                    onReveal(item.promptId);
                }
            }

            if (onRemove is not null)
            {
                ig.SameLine();
                if (ig.SmallButton("Remove"))
                {
                    _log.TraceEvent("queue.item.remove.clicked",
                        $"prompt_id={item.promptId} prompt_number={item.number} running={running} " +
                        $"workflow={run?.workflow} status={statusText}");
                    onRemove(item.promptId);
                }
            }
        } finally
        {
            ig.PopID();
        }
    }
}
