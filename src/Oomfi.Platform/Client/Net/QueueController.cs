namespace Oomfi.Platform;

/// <summary>
/// Queue control actor extracted from OmfiServer.
///
/// Owns the queue policy state machine (<see cref="RunMode"/>), batch count,
/// queue status snapshot, and all queue-mutating actions (queue, interrupt,
/// clear, delete). The server actor still owns connection lifecycle,
/// execution event routing, media fetches, and hydration; this actor owns
/// the "how do we drive the queue" domain.
///
/// Port of <c>net/queue_controller.py:QueueController</c>. Injected
/// collaborators keep the same shape as Python:
/// <list type="bullet">
///   <item><see cref="ComfyClient"/> client -- HTTP queue operations.</item>
///   <item><see cref="WSListener"/> listener -- live execution state reads.</item>
///   <item><see cref="INotifier"/>? notifier -- push notifications.</item>
///   <item>workflowProvider -- callable returning (workflow, activeId) when a
///         prompt needs to be queued, avoiding a direct workspace reach-through.</item>
///   <item><see cref="WorkflowOutputHistory"/> outputHistory -- prompt/run tracking.</item>
///   <item>workspaceLabel -- callable returning the human label for a workflow id.</item>
///   <item>onRefresh -- callback to trigger a server-wide panel refresh.</item>
/// </list>
/// </summary>
public sealed class QueueController
{
    private static readonly TraceLogger _trace = TraceLogger.Get("comfy.queue_controller");

    /// <summary>
    /// Upper bound matching ComfyUI's Comfy.QueueButton.BatchCountLimit default.
    /// Kept as a module constant so UI + server agree on the clamp without
    /// tracking the number through function parameters.
    /// </summary>
    public const int BatchCountLimit = 1024;

    private readonly ComfyClient                                    _client;
    private readonly WSListener                                     _listener;
    private readonly INotifier?                                     _notifier;
    private readonly Func<(WorkflowGraph Graph, string? ActiveId)?> _workflowProvider;
    private readonly IWorkflowOutputHistory                         _outputHistory;
    private readonly Func<string?, string>                          _workspaceLabel;
    private readonly Action                                         _onRefresh;

    private QueueStatus _queueStatus = new();
    private RunMode     _runMode     = RunMode.Manual;
    private int         _batchCount  = 1;

    public QueueController(
        ComfyClient client,
        WSListener listener,
        INotifier? notifier,
        Func<(WorkflowGraph Graph, string? ActiveId)?> workflowProvider,
        IWorkflowOutputHistory outputHistory,
        Func<string?, string> workspaceLabel,
        Action onRefresh)
    {
        _client = client;
        _listener = listener;
        _notifier = notifier;
        _workflowProvider = workflowProvider;
        _outputHistory = outputHistory;
        _workspaceLabel = workspaceLabel;
        _onRefresh = onRefresh;
    }

    public QueueStatus QueueStatus => _queueStatus;

    public RunMode RunMode
    {
        get => _runMode;
        set
        {
            if (_runMode == value) return;
            _trace.TraceEvent("runner.mode.change", value.ToString());
            _runMode = value;
        }
    }

    public int BatchCount
    {
        get => _batchCount;
        set
        {
            var clamped = Math.Max(1, Math.Min(BatchCountLimit, value));
            if (clamped == _batchCount) return;
            _trace.TraceEvent("runner.batch.change", $"count={clamped}");
            _batchCount = clamped;
        }
    }

    /// <summary>
    /// Running + pending queue items. Matches ComfyUI frontend's
    /// <c>activeJobsCount</c> shape: a count the Runner shows when non-zero
    /// and pulses to telegraph live work.
    /// </summary>
    public int GetActiveCount() => _queueStatus.Running.Count + _queueStatus.Pending.Count;

    /// <summary>
    /// True when the active workspace tab holds a workflow ready to queue.
    /// Exposed as a queue-side predicate so affordances like the Runner panel
    /// can ask the one actor that owns "can I queue a prompt right now".
    /// </summary>
    public bool WorkspaceHasWorkflow() => _workflowProvider() is not null;

    public ServerExecutionView ExecutionView()
    {
        var l = _listener;
        return new ServerExecutionView(
            Connected: l.ServerConnected,
            Reconnecting: l.ServerReconnecting,
            Executing: l.IsExecuting,
            QueueRemaining: l.QueueRemaining,
            ActiveCount: GetActiveCount(),
            PromptId: l.CurrentPromptId,
            NodeId: l.CurrentNode,
            Progress: l.Progress,
            ProgressValue: l.ProgressValue,
            ProgressMax: l.ProgressMax,
            CachedCount: l.CachedNodes.Count,
            ExecutedCount: l.ExecutedNodes.Count,
            Error: l.LastError,
            RunMode: _runMode,
            BatchCount: _batchCount);
    }

    public void SetSnapshot(QueueStatus? queueStatus)
        => _queueStatus = queueStatus ?? new QueueStatus();

    public void RequestQueueSnapshot(Action<QueueStatus> onLoaded)
    {
        if (!_client.IsConnected)
        {
            _trace.TraceEvent("server.queue.snapshot.aborted", "reason=disconnected");
            onLoaded(new QueueStatus());
            return;
        }
        _trace.TraceEvent("server.queue.snapshot.requested", _client.Address);

        var client = _client;
        AsyncThread.Run(async () =>
        {
            var raw = await client.GetQueueAsync();
            if (!client.IsConnected)
            {
                _trace.TraceEvent("server.queue.snapshot.aborted", $"reason=disconnected address={client.Address}");
                onLoaded(new QueueStatus());
                return;
            }
            var status = QueueStatus.FromRaw(raw);
            _trace.TraceEvent("server.queue.snapshot.loaded",
                $"running={status.Running.Count} pending={status.Pending.Count}");
            onLoaded(status);
        });
    }

    /// <summary>
    /// Queue the active workflow <paramref name="count"/> times (default: batch count).
    /// <paramref name="count"/> overrides the current batch count (used by
    /// internal callers like auto-trigger modes that want a single-shot queue
    /// regardless of the batch setting). <paramref name="front"/>=true posts
    /// each copy at the head of the queue, mirroring ComfyUI's Shift+Run behavior.
    /// </summary>
    public void QueuePrompt(int? count = null, bool front = false)
    {
        var queueId = Guid.NewGuid().ToString("N")[..12];
        var provided = _workflowProvider();
        if (provided is null)
        {
            _trace.TraceEvent("workflow.queue.rejected", $"req={queueId} reason=no_workflow");
            _notifier?.Push("No workflow loaded", duration: 3.0);
            return;
        }

        var (workflow, workflowId) = provided.Value;

        var missing = workflow.GetMissingNodeTypes().OrderBy(s => s).ToList();
        if (missing.Count > 0)
        {
            var sample = string.Join(", ", missing.Take(3));
            _trace.TraceEvent("workflow.queue.rejected",
                $"req={queueId} reason=missing_node_types missing_count={missing.Count} sample={sample}");
            var more = missing.Count <= 3 ? "" : $" +{missing.Count - 3} more";
            _notifier?.Push($"Cannot queue workflow: missing node types ({sample}{more})", duration: 6.0);
            return;
        }

        var prompt = workflow.ToApiFormat();
        if (prompt.Count == 0)
        {
            _trace.TraceEvent("workflow.queue.rejected",
                $"req={queueId} reason=empty_workflow workflow_id={workflowId}");
            _notifier?.Push("Empty workflow", duration: 3.0);
            return;
        }

        var batch = Math.Max(1, count ?? _batchCount);
        _trace.TraceEvent("workflow.queue.requested",
            $"req={queueId} workflow_id={workflowId} node_count={prompt.Count} batch={batch} front={front}");

        var client = _client;
        var notifier = _notifier;
        var outputHistory = _outputHistory;
        var workspaceLabel = _workspaceLabel;
        var onRefresh = _onRefresh;

        AsyncThread.Run(async () =>
        {
            using var span = _trace.TraceSpan($"workflow.queue req={queueId}");
            var accepted = 0;
            for (var i = 0; i < batch; i++)
            {
                var result = await client.QueuePromptAsync(prompt, front: front);
                if (result is not null && result.TryGetValue("prompt_id", out var pidVal) && pidVal is string pid && !string.IsNullOrEmpty(pid))
                {
                    accepted++;
                    if (workflowId is not null)
                    {
                        var qnum = result.TryGetValue("number", out var nv) && nv is long nl ? (int?)nl : null;
                        outputHistory.BindPrompt(pid, workflowId,
                            workflowLabel: workspaceLabel(workflowId),
                            queueNumber: qnum);
                    }
                    _trace.TraceEvent("workflow.queue.accepted", $"req={queueId} prompt_id={pid}");
                }
                else if (result is not null && result.TryGetValue("node_errors", out var neVal) && neVal is IReadOnlyDictionary<string, object?> errs && errs.Count > 0)
                {
                    _trace.TraceErr("workflow.queue.validation_error", $"req={queueId} errors={errs.Count}");
                    notifier?.Push($"Validation errors: {errs.Count} nodes", duration: 5.0);
                    break;
                }
                else
                {
                    _trace.TraceErr("workflow.queue.failed", $"req={queueId}");
                    notifier?.Push("Failed to queue prompt", duration: 5.0);
                    break;
                }
            }
            onRefresh();
            _trace.TraceEvent("workflow.queue.completed",
                $"req={queueId} batch={batch} accepted={accepted}");
            if (accepted > 1) notifier?.Push($"Queued {accepted} prompts", duration: 2.0);
        });
    }

    public void Interrupt()
    {
        _trace.TraceEvent("queue.interrupt.requested",
            $"executing={_listener.IsExecuting} remaining={_listener.QueueRemaining}");
        var client = _client;
        var notifier = _notifier;
        var onRefresh = _onRefresh;
        AsyncThread.Run(async () =>
        {
            await client.InterruptAsync();
            onRefresh();
            _trace.TraceEvent("queue.interrupt.completed");
            notifier?.Push("Interrupted", duration: 2.0);
        });
    }

    public void ClearQueue()
    {
        _trace.TraceEvent("queue.clear.requested", $"remaining={_listener.QueueRemaining}");
        var client = _client;
        var notifier = _notifier;
        var onRefresh = _onRefresh;
        AsyncThread.Run(async () =>
        {
            await client.ClearQueueAsync();
            onRefresh();
            _trace.TraceEvent("queue.clear.completed");
            notifier?.Push("Queue cleared", duration: 2.0);
        });
    }

    public void DeleteQueueItems(IReadOnlyList<string> promptIds)
    {
        if (promptIds.Count == 0) return;
        _trace.TraceEvent("queue.items.remove.requested", $"count={promptIds.Count}");
        var client = _client;
        var notifier = _notifier;
        var onRefresh = _onRefresh;
        AsyncThread.Run(async () =>
        {
            await client.DeleteQueueItemsAsync(promptIds);
            onRefresh();
            _trace.TraceEvent("queue.items.remove.completed", $"count={promptIds.Count}");
            notifier?.Push($"Removed {promptIds.Count} queued item(s)", duration: 2.0);
        });
    }
}
