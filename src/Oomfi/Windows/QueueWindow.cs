namespace Oomfi;

/// <summary>Execution queue display with task management and server visibility.</summary>
public sealed class QueueWindow : BaseWindow<OomfiApp>
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.queue");

    private static readonly Vec4 colExecuting = new(0.2f, 0.8f, 0.2f, 1.0f);
    private static readonly Vec4 colError     = new(1.0f, 0.3f, 0.3f, 1.0f);

    private          AppNet?               _server;
    private readonly WorkflowOutputHistory _outputHistory;
    private readonly Func<string?, string> _workflowLabel;
    private          QueueStatus?          _pendingQueue;
    private          bool                  _pollInFlight;
    private          double                _lastPollAt;

    /// <summary>Optional callback when the user chooses to reveal a queued prompt's output.</summary>
    public Action<string>? OnRevealPrompt { get; set; }

    public override string  Title => "Queue";
    public override string? Icon  => null;

    public QueueWindow(OomfiApp app, WorkflowOutputHistory outputHistory, Func<string?, string> workflowLabel)
        : base(app)
    {
        _outputHistory = outputHistory;
        _workflowLabel = workflowLabel;
    }

    public void BindServer(AppNet server)
    {
        _server       = server;
        _pendingQueue = null;
        _pollInFlight = false;
        _lastPollAt   = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        _log.TraceEvent("queue.window.bound", $"address={server.Address}");
    }

    public override void GUI_Inside()
    {
        AppNet? server = _server;
        if (server is null)
        {
            ImGui.TextDisabled("Not connected");
            return;
        }
        ServerExecutionView view = server.ExecutionView();

        PollQueue();
        DrainQueue();

        GuiStatusLine(view);
        ImGui.Separator();

        if (view.Executing) GuiExecution(view);
        if (view.Error is not null) GuiError(view);

        GuiQueue(server);
        ImGui.Separator();
        GuiStats(view);
        GuiServerStats(server);
        GuiControls();
    }

    private static void GuiStatusLine(ServerExecutionView view)
    {
        if (view.Reconnecting)
        {
            ImGui.TextColored(new Vec4(1.0f, 0.75f, 0.2f, 1.0f), "Reconnecting");
        }
        else if (!view.Connected)
        {
            ImGui.TextDisabled("Disconnected");
        }
        else if (view.Executing)
        {
            ImGui.TextColored(colExecuting, "Executing");
        }
        else
        {
            ImGui.Text("Idle");
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"Queue: {view.QueueRemaining}");
    }

    private static void GuiExecution(ServerExecutionView view)
    {
        string? promptId = view.PromptId;
        if (!string.IsNullOrEmpty(promptId))
        {
            string shortId = promptId.Length > 16 ? $"{promptId[..12]}..." : promptId;
            ImGui.Text($"Prompt: {shortId}");
        }

        if (!string.IsNullOrEmpty(view.NodeId))
        {
            ImGui.Text($"Node: {view.NodeId}");
            string overlay = $"{view.ProgressValue}/{view.ProgressMax}";
            ImGui.ProgressBar((float)view.Progress, new Vec2(-1, 0), overlay);
        }
        ImGui.Spacing();
    }

    private static void GuiError(ServerExecutionView view)
    {
        ExecutionError? err = view.Error;
        if (err is null) return;
        ImGui.Separator();
        ImGui.TextColored(colError, "Last Error:");
        ImGui.TextWrapped($"{err.NodeType} ({err.NodeId}): {err.ExceptionMessage}");
    }

    private void GuiQueue(AppNet server)
    {
        GuiQueueListing(
            server.QueueStatus,
            OnRevealPrompt,
            promptId => server.DeleteQueueItems([promptId]));
    }

    private static void GuiStats(ServerExecutionView view) =>
        ImGui.Text($"Cached: {view.CachedCount}  Executed: {view.ExecutedCount}");

    private static void GuiServerStats(AppNet server)
    {
        SystemStats? stats = server.SystemStats;
        if (stats is null) return;
        ImGui.Separator();
        ImGui.TextDisabled("Server");
        if (!string.IsNullOrEmpty(stats.ComfyuiVersion))
            ImGui.TextDisabled($"ComfyUI {stats.ComfyuiVersion}");
        if (stats.Devices.Count == 0) return;
        DeviceInfo device   = stats.Devices[0];
        double     totalGib = device.VramTotal != 0 ? device.VramTotal / Math.Pow(1024, 3) : 0.0;
        double     usedGib  = device.VramTotal != 0 ? device.VramUsed / Math.Pow(1024, 3) : 0.0;
        ImGui.Text($"{device.Name}: {usedGib:F1} / {totalGib:F1} GiB");
    }

    private void GuiControls()
    {
        if (ImGui.Button("Clear Queue") && _server is not null)
            _server.ClearQueue();
        ImGui.SameLine();
        if (ImGui.Button("Free Memory") && _server is not null)
            _server.FreeMemory();
        ImGui.SameLine();
        if (ImGui.Button("Refresh"))
        {
            _lastPollAt = 0.0;
            PollQueue(true);
        }
    }

    private void GuiQueueListing(
        QueueStatus? status,
        Action<string>? onReveal,
        Action<string>? onRemove,
        int maxPending = 12,
        string emptyHint = "Queue is empty")
    {
        if (status is null)
        {
            ImGui.TextDisabled("Fetching queue snapshot...");
            return;
        }

        if (status.Running.Count > 0)
        {
            ImGui.TextDisabled("Running");
            for (int i = 0; i < status.Running.Count; i++)
            {
                GuiQueueItem(status.Running[i], true, onReveal, null);
            }
        }

        if (status.Pending.Count > 0)
        {
            if (status.Running.Count > 0) ImGui.Spacing();
            ImGui.TextDisabled("Pending");
            int limit = Math.Min(status.Pending.Count, maxPending);
            for (int i = 0; i < limit; i++)
            {
                GuiQueueItem(status.Pending[i], false, onReveal, onRemove);
            }
        }
        else if (status.Running.Count == 0)
        {
            ImGui.TextDisabled(emptyHint);
        }
    }

    private void GuiQueueItem(
        QueueItem item,
        bool running,
        Action<string>? onReveal,
        Action<string>? onRemove)
    {
        ImGui.PushID(item.PromptId);
        try
        {
            PromptRun? run           = _outputHistory.RunForPrompt(item.PromptId);
            string     workflowLabel = "";
            string     statusText    = running ? "running" : "queued";
            if (run is not null)
            {
                workflowLabel = !string.IsNullOrEmpty(run.WorkflowLabel)
                    ? run.WorkflowLabel
                    : _workflowLabel(run.WorkflowId);
                statusText = run.Status;
            }

            string promptShort = item.PromptId.Length > 12 ? item.PromptId[..12] : item.PromptId;
            ImGui.Text($"#{item.Number}  {promptShort}");
            if (!string.IsNullOrEmpty(workflowLabel))
            {
                ImGui.SameLine();
                ImGui.TextDisabled(workflowLabel);
            }
            ImGui.SameLine();
            ImGui.TextDisabled(statusText);

            if (onReveal is not null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Show"))
                {
                    _log.TraceEvent("queue.item.reveal.clicked",
                        $"prompt_id={item.PromptId} prompt_number={item.Number} running={running} " +
                        $"workflow_id={run?.WorkflowId} status={statusText}");
                    onReveal(item.PromptId);
                }
            }

            if (onRemove is not null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                {
                    _log.TraceEvent("queue.item.remove.clicked",
                        $"prompt_id={item.PromptId} prompt_number={item.Number} running={running} " +
                        $"workflow_id={run?.WorkflowId} status={statusText}");
                    onRemove(item.PromptId);
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void PollQueue(bool force = false)
    {
        AppNet? server = _server;
        if (server is null || !server.IsConnected || _pollInFlight) return;
        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        if (!force && now - _lastPollAt < 1.0) return;
        _pollInFlight = true;
        _lastPollAt   = now;
        server.RequestQueueSnapshot(AcceptPolledQueue);
    }

    private void AcceptPolledQueue(QueueStatus queueStatus) => _pendingQueue = queueStatus;

    private void DrainQueue()
    {
        if (_pendingQueue is null) return;
        AppNet? server = _server;
        if (server is null)
        {
            _pendingQueue = null;
            _pollInFlight = false;
            return;
        }
        server.SetSnapshot(_pendingQueue, server.SystemStats);
        _pendingQueue = null;
        _pollInFlight = false;
    }
}
