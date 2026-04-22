namespace Oomfi.Platform;

/// <summary>
/// Events emitted by <see cref="WSListener"/> for GUI subscribers.
///
/// These are <i>semantic</i> -- they describe what happened in terms the GUI
/// cares about, not raw ComfyUI protocol strings. Each event carries keyword
/// arguments relevant to that event type, carried here via the
/// <see cref="ListenerEventArgs"/> bag so subscribers don't need one lambda
/// shape per event.
/// Port of <c>client/ws_listener.py:ListenerEvent</c>.
/// </summary>
public enum ListenerEvent
{
    Connected,              // server connection established
    Disconnected,           // server connection lost
    Reconnecting,           // auto-retry underway
    Reconnected,            // server recovered after a drop
    QueueUpdate,            // Remaining
    ExecutionStart,         // PromptId
    NodeStart,              // PromptId, NodeId
    NodeCached,             // PromptId, Nodes
    NodeProgress,           // PromptId, NodeId, Value, Max, Fraction
    NodeComplete,           // PromptId, NodeId, Images
    ExecutionComplete,      // PromptId
    ExecutionError,         // PromptId, Error
    ExecutionInterrupted,   // PromptId
    Preview,                // Data
}

/// <summary>
/// Keyword-style payload for <see cref="ListenerEvent"/> callbacks. Only the
/// fields relevant to the specific event are populated -- Python delivered
/// this via <c>**kwargs</c>, here we keep one nominal type so consumers can
/// destructure without allocating per-event record types.
/// </summary>
public sealed class ListenerEventArgs
{
    public string? PromptId;
    public string? NodeId;
    public int Remaining;
    public IReadOnlyList<string>? Nodes;
    public int Value;
    public int Max;
    public double Fraction;
    public IReadOnlyList<ImageRef>? Images;
    public ExecutionError? Error;
    public byte[]? Data;
    public string? Source;
    public string? Reason;
}

/// <summary>
/// Semantic event dispatcher bridging ComfyClient WS events to the GUI.
///
/// Sits between ComfyClient's raw WS events (JSON dicts with 'type' strings)
/// and the GUI layer. Subscribes to every raw event, maintains an execution
/// state model (which prompt, which node, progress, cached/executed sets),
/// and re-emits clean semantic events that GUI windows can subscribe to
/// without knowing anything about the ComfyUI wire protocol.
///
/// Architecture: ComfyClient WS loop -&gt; raw events -&gt; WSListener -&gt; semantic events -&gt; GUI.
///
/// The separation matters because:
/// <list type="bullet">
///   <item>Raw events use implicit conventions (e.g. <c>executing</c> with node=null
///         means "prompt finished") that GUI code should never parse directly.</item>
///   <item>Execution state (progress, node tracking, error history) is shared
///         across multiple windows (queue, preview, console) -- WSListener owns
///         it once.</item>
///   <item>GUI callbacks can safely read WSListener state from the main thread
///         because all mutations are simple assignments.</item>
/// </list>
/// Port of <c>client/ws_listener.py:WSListener</c>.
/// </summary>
public sealed class WSListener
{
    private static readonly TraceLogger _trace = TraceLogger.Get("comfy.ws_listener");

    // ── Execution state ────────────────────────────────────────────────
    // These are the "model" that GUI windows poll each frame.
    public string? CurrentPromptId;
    public string? CurrentNode;
    public double Progress;
    public int ProgressValue;
    public int ProgressMax;
    public HashSet<string> CachedNodes = new();
    public HashSet<string> ExecutedNodes = new();
    public bool IsExecuting;
    public ExecutionError? LastError;
    public List<ImageRef> LastImages = new();
    public byte[]? PreviewImage;
    public int QueueRemaining;
    public bool ServerConnected;
    public bool ServerReconnecting;

    // event -> list[callback]. Callbacks receive a ListenerEventArgs bag.
    private readonly Dictionary<ListenerEvent, List<Action<ListenerEventArgs>>> _cbs = new();

    // Bound client reference (for unbind).
    private ComfyClient? _client;

    // Held delegate refs so Off() removes the exact instances added in Bind().
    private Action<string, IReadOnlyDictionary<string, object?>>? _hStatus;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hServerConn;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hServerRecon;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hServerDisc;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hServerReconing;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecStart;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecCached;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecuting;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecuted;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hProgress;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecSuccess;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecError;
    private Action<string, IReadOnlyDictionary<string, object?>>? _hExecInterrupted;
    private Action<byte[]>?                                       _hPreview;

    // ════════════════════════════════════════════════════════════════════════
    // Public API -- subscribe / unsubscribe
    // ════════════════════════════════════════════════════════════════════════

    public void On(ListenerEvent evt, Action<ListenerEventArgs> callback)
    {
        if (!_cbs.TryGetValue(evt, out var list)) _cbs[evt] = list = new();
        list.Add(callback);
    }

    public void Off(ListenerEvent evt, Action<ListenerEventArgs> callback)
    {
        if (_cbs.TryGetValue(evt, out var list)) list.Remove(callback);
    }

    // ════════════════════════════════════════════════════════════════════════
    // Binding -- wire to a ComfyClient
    // ════════════════════════════════════════════════════════════════════════

    public void Bind(ComfyClient client)
    {
        if (_client is not null) Unbind();
        _client = client;

        _hStatus = OnStatus;
        _hServerConn = OnServerConnected;
        _hServerRecon = OnServerReconnected;
        _hServerDisc = OnServerDisconnected;
        _hServerReconing = OnServerReconnecting;
        _hExecStart = OnExecutionStart;
        _hExecCached = OnExecutionCached;
        _hExecuting = OnExecuting;
        _hExecuted = OnExecuted;
        _hProgress = OnProgress;
        _hExecSuccess = OnExecutionSuccess;
        _hExecError = OnExecutionError;
        _hExecInterrupted = OnExecutionInterrupted;
        _hPreview = OnPreview;

        client.On("status", _hStatus);
        client.On("server.connected", _hServerConn);
        client.On("server.reconnected", _hServerRecon);
        client.On("server.disconnected", _hServerDisc);
        client.On("server.reconnecting", _hServerReconing);
        client.On("execution_start", _hExecStart);
        client.On("execution_cached", _hExecCached);
        client.On("executing", _hExecuting);
        client.On("executed", _hExecuted);
        client.On("progress", _hProgress);
        client.On("execution_success", _hExecSuccess);
        client.On("execution_error", _hExecError);
        client.On("execution_interrupted", _hExecInterrupted);
        client.OnPreview(_hPreview);
    }

    public void Unbind()
    {
        var c = _client;
        if (c is null) return;
        if (_hStatus is not null) c.Off("status", _hStatus);
        if (_hServerConn is not null) c.Off("server.connected", _hServerConn);
        if (_hServerRecon is not null) c.Off("server.reconnected", _hServerRecon);
        if (_hServerDisc is not null) c.Off("server.disconnected", _hServerDisc);
        if (_hServerReconing is not null) c.Off("server.reconnecting", _hServerReconing);
        if (_hExecStart is not null) c.Off("execution_start", _hExecStart);
        if (_hExecCached is not null) c.Off("execution_cached", _hExecCached);
        if (_hExecuting is not null) c.Off("executing", _hExecuting);
        if (_hExecuted is not null) c.Off("executed", _hExecuted);
        if (_hProgress is not null) c.Off("progress", _hProgress);
        if (_hExecSuccess is not null) c.Off("execution_success", _hExecSuccess);
        if (_hExecError is not null) c.Off("execution_error", _hExecError);
        if (_hExecInterrupted is not null) c.Off("execution_interrupted", _hExecInterrupted);
        if (_hPreview is not null) c.OffPreview(_hPreview);
        _client = null;
    }

    // ════════════════════════════════════════════════════════════════════════
    // State management
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>Reset all execution state. Does NOT clear callback registrations.</summary>
    public void Reset()
    {
        CurrentPromptId = null;
        CurrentNode = null;
        Progress = 0.0;
        ProgressValue = 0;
        ProgressMax = 0;
        CachedNodes = new();
        ExecutedNodes = new();
        IsExecuting = false;
        LastError = null;
        LastImages = new();
        PreviewImage = null;
        QueueRemaining = 0;
    }

    private static string Tag(object? v) => v is null ? "none" : v.ToString() ?? "none";

    private void TraceStateTransition(string evt, object? from, object? to)
    {
        if (Equals(from, to)) return;
        _trace.TraceTransition(evt, Tag(from), Tag(to));
    }

    // ════════════════════════════════════════════════════════════════════════
    // Raw -> semantic handlers
    // ════════════════════════════════════════════════════════════════════════

    private static T GetOr<T>(IReadOnlyDictionary<string, object?> d, string key, T fallback)
        => d.TryGetValue(key, out var v) && v is T t ? t : fallback;

    private void OnStatus(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var status = GetOr(data, "status", (IReadOnlyDictionary<string, object?>?)null);
        var execInfo = status is null ? null
            : GetOr(status, "exec_info", (IReadOnlyDictionary<string, object?>?)null);
        var remainingRaw = execInfo is null ? 0L : GetOr<long>(execInfo, "queue_remaining", 0);
        var remaining = (int)remainingRaw;
        var prev = QueueRemaining;
        QueueRemaining = remaining;
        TraceStateTransition("ws.queue.remaining", prev, remaining);
        Emit(ListenerEvent.QueueUpdate, new ListenerEventArgs { Remaining = remaining });
    }

    private void OnServerConnected(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var prev = ServerReconnecting ? "reconnecting" : "disconnected";
        ServerConnected = true;
        ServerReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        Emit(ListenerEvent.Connected, new ListenerEventArgs { Source = data["source"] as string });
    }

    private void OnServerReconnected(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var prev = ServerReconnecting ? "reconnecting" : "disconnected";
        ServerConnected = true;
        ServerReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        Emit(ListenerEvent.Reconnected, new ListenerEventArgs { Source = data.GetValueOrDefault("source") as string });
    }

    private void OnServerDisconnected(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var prev = ServerReconnecting ? "reconnecting" : (ServerConnected ? "connected" : "disconnected");
        Reset();
        ServerConnected = false;
        ServerReconnecting = false;
        TraceStateTransition("ws.connection", prev, "disconnected");
        Emit(ListenerEvent.Disconnected, new ListenerEventArgs { Reason = data.GetValueOrDefault("reason") as string });
    }

    private void OnServerReconnecting(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        // Reconnecting is a distinct semantic state from a deliberate/manual
        // disconnect. UI surfaces should be able to communicate "backend is
        // gone, retry loop is active" without pretending everything is simply
        // disconnected and inert.
        var prev = ServerConnected ? "connected" : "disconnected";
        Reset();
        ServerConnected = false;
        ServerReconnecting = true;
        TraceStateTransition("ws.connection", prev, "reconnecting");
        Emit(ListenerEvent.Reconnecting, new ListenerEventArgs { Reason = data.GetValueOrDefault("reason") as string });
    }

    private void OnExecutionStart(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        var prevPrompt = CurrentPromptId;
        CurrentPromptId = pid;
        CurrentNode = null;
        Progress = 0.0;
        ProgressValue = 0;
        ProgressMax = 0;
        CachedNodes = new();
        ExecutedNodes = new();
        IsExecuting = true;
        LastError = null;
        LastImages = new();
        PreviewImage = null;
        TraceStateTransition("ws.execution.prompt", prevPrompt, pid);
        TraceStateTransition("ws.execution.active", "idle", "executing");
        Emit(ListenerEvent.ExecutionStart, new ListenerEventArgs { PromptId = pid });
    }

    private void OnExecutionCached(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        var nodes = data.TryGetValue("nodes", out var n) && n is IEnumerable<object?> ns
            ? ns.OfType<string>().ToList() : new List<string>();
        foreach (var node in nodes) CachedNodes.Add(node);
        Emit(ListenerEvent.NodeCached, new ListenerEventArgs { PromptId = pid, Nodes = nodes });
    }

    private void OnExecuting(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        // ComfyUI protocol quirk: when data['node'] is null, the entire prompt
        // has finished executing. We don't emit ExecutionComplete here -- that
        // comes from 'execution_success'. This event only tracks which node is
        // currently live.
        var pid = GetOr(data, "prompt_id", "");
        var node = data.TryGetValue("node", out var nv) ? nv : null;  // null means "prompt done"

        if (node is string nodeStr)
        {
            var prevNode = CurrentNode;
            CurrentNode = nodeStr;
            Progress = 0.0;
            ProgressValue = 0;
            ProgressMax = 0;
            TraceStateTransition("ws.execution.node", prevNode, nodeStr);
            Emit(ListenerEvent.NodeStart, new ListenerEventArgs { PromptId = pid, NodeId = nodeStr });
        }
        else
        {
            var prevNode = CurrentNode;
            CurrentNode = null;
            TraceStateTransition("ws.execution.node", prevNode, "none");
        }
    }

    private void OnExecuted(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        var node = GetOr(data, "node", "");
        var output = GetOr(data, "output", (IReadOnlyDictionary<string, object?>?)null);
        ExecutedNodes.Add(node);
        Progress = 1.0;

        List<ImageRef> images;
        if (output is not null
            && output.TryGetValue("images", out var rawImgs)
            && rawImgs is IEnumerable<object?> imgList)
        {
            var dicts = imgList.OfType<IReadOnlyDictionary<string, object?>>();
            images = ImageRef.FromRaw(dicts);
        }
        else
        {
            images = new();
        }
        if (images.Count > 0) LastImages = images;

        Emit(ListenerEvent.NodeComplete, new ListenerEventArgs
        {
            PromptId = pid, NodeId = node, Images = images,
        });
    }

    private void OnProgress(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        var node = GetOr(data, "node", "");
        var val = (int)GetOr<long>(data, "value", 0);
        var mx = (int)GetOr<long>(data, "max", 0);
        var frac = mx > 0 ? (double)val / mx : 0.0;
        ProgressValue = val;
        ProgressMax = mx;
        Progress = frac;
        Emit(ListenerEvent.NodeProgress, new ListenerEventArgs
        {
            PromptId = pid, NodeId = node, Value = val, Max = mx, Fraction = frac,
        });
    }

    private void OnExecutionSuccess(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        IsExecuting = false;
        CurrentNode = null;
        Progress = 1.0;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        Emit(ListenerEvent.ExecutionComplete, new ListenerEventArgs { PromptId = pid });
    }

    private void OnExecutionError(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        var err = new ExecutionError
        {
            PromptId = pid,
            NodeId = GetOr(data, "node_id", ""),
            NodeType = GetOr(data, "node_type", ""),
            ExceptionType = GetOr(data, "exception_type", ""),
            ExceptionMessage = GetOr(data, "exception_message", ""),
            Traceback = data.TryGetValue("traceback", out var tb) && tb is IEnumerable<object?> tbl
                ? tbl.OfType<string>().ToList() : new(),
        };
        IsExecuting = false;
        CurrentNode = null;
        LastError = err;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        _trace.TraceErr("ws.execution_error", $"{err.NodeType}:{err.NodeId} {err.ExceptionMessage}");
        Emit(ListenerEvent.ExecutionError, new ListenerEventArgs { PromptId = pid, Error = err });
    }

    private void OnExecutionInterrupted(string _etype, IReadOnlyDictionary<string, object?> data)
    {
        var pid = GetOr(data, "prompt_id", "");
        IsExecuting = false;
        CurrentNode = null;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        Emit(ListenerEvent.ExecutionInterrupted, new ListenerEventArgs { PromptId = pid });
    }

    private void OnPreview(byte[] jpegBytes)
    {
        PreviewImage = jpegBytes;
        Emit(ListenerEvent.Preview, new ListenerEventArgs { Data = jpegBytes });
    }

    // ════════════════════════════════════════════════════════════════════════
    // Internal -- event emission
    // ════════════════════════════════════════════════════════════════════════

    private void Emit(ListenerEvent evt, ListenerEventArgs args)
    {
        _trace.TraceEvent($"ws.{evt}");
        if (!_cbs.TryGetValue(evt, out var list)) return;
        foreach (var cb in list)
        {
            try { cb(args); }
            catch (Exception) { _trace.TraceErr("ws_listener.cb_failed", evt.ToString()); }
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // Convenience -- connection lifecycle events (compat shims)
    // ════════════════════════════════════════════════════════════════════════

    public void NotifyConnected() => Emit(ListenerEvent.Connected, new ListenerEventArgs());
    public void NotifyDisconnected()
    {
        Reset();
        Emit(ListenerEvent.Disconnected, new ListenerEventArgs());
    }

    public override string ToString()
    {
        var nCbs = _cbs.Values.Sum(v => v.Count);
        var state = IsExecuting ? "executing" : "idle";
        var bound = _client is not null ? $" bound={_client}" : "";
        return $"<WSListener [{state}] {nCbs} callbacks{bound}>";
    }
}
