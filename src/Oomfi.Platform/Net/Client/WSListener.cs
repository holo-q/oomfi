using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// Events emitted by <see cref="WsListener"/> for GUI subscribers.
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
    Connected,            // server connection established
    Disconnected,         // server connection lost
    Reconnecting,         // auto-retry underway
    Reconnected,          // server recovered after a drop
    QueueUpdate,          // Remaining
    ExecutionStart,       // PromptId
    NodeStart,            // PromptId, NodeId
    NodeCached,           // PromptId, Nodes
    NodeProgress,         // PromptId, NodeId, Value, Max, Fraction
    NodeComplete,         // PromptId, NodeId, Images
    ExecutionComplete,    // PromptId
    ExecutionError,       // PromptId, Error
    ExecutionInterrupted, // PromptId
    Preview               // Data
}

/// <summary>
/// Keyword-style payload for <see cref="ListenerEvent"/> callbacks. Only the
/// fields relevant to the specific event are populated -- Python delivered
/// this via <c>**kwargs</c>, here we keep one nominal type so consumers can
/// destructure without allocating per-event record types.
/// </summary>
public sealed class ListenerEventArgs
{
    public string?                  promptId;
    public string?                  nodeId;
    public int                      remaining;
    public IReadOnlyList<string>?   nodes;
    public int                      value;
    public int                      max;
    public double                   fraction;
    public IReadOnlyList<ImageRef>? images;
    public RunError?          error;
    public byte[]?                  data;
    public string?                  source;
    public string?                  reason;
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
public sealed class WsListener
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.comfy.ws");

    // ── Execution state ────────────────────────────────────────────────
    // These are the "model" that GUI windows poll each frame.
    public string?         currentPromptId;
    public string?         currentNode;
    public double          progress;
    public int             progressValue;
    public int             progressMax;
    public HashSet<string> cachedNodes   = new();
    public HashSet<string> executedNodes = new();
    public bool            isExecuting;
    public RunError? lastError;
    public List<ImageRef>  lastImages = new();
    public byte[]?         previewImage;
    public int             queueRemaining;
    public bool            serverConnected;
    public bool            serverReconnecting;

    // event -> list[callback]. Callbacks receive a ListenerEventArgs bag.
    private readonly Dictionary<ListenerEvent, List<Action<ListenerEventArgs>>> _cbs = new();

    // Attached client reference (for detach).
    private ComfyClient? _client;

    // Held delegate refs so Off() removes the exact instances added in AttachClient().
    private Action<ComfyWsMessage>? _hStatus;
    private Action<ComfyWsMessage>? _hServerConn;
    private Action<ComfyWsMessage>? _hServerRecon;
    private Action<ComfyWsMessage>? _hServerDisc;
    private Action<ComfyWsMessage>? _hServerReconing;
    private Action<ComfyWsMessage>? _hExecStart;
    private Action<ComfyWsMessage>? _hExecCached;
    private Action<ComfyWsMessage>? _hExecuting;
    private Action<ComfyWsMessage>? _hExecuted;
    private Action<ComfyWsMessage>? _hProgress;
    private Action<ComfyWsMessage>? _hExecSuccess;
    private Action<ComfyWsMessage>? _hExecError;
    private Action<ComfyWsMessage>? _hExecInterrupted;
    private Action<byte[]>?         _hPreview;

    // ════════════════════════════════════════════════════════════════════════
    // Public API -- subscribe / unsubscribe
    // ════════════════════════════════════════════════════════════════════════

    public void On(ListenerEvent evt, Action<ListenerEventArgs> callback)
    {
        if (!_cbs.TryGetValue(evt, out List<Action<ListenerEventArgs>>? list)) _cbs[evt] = list = new List<Action<ListenerEventArgs>>();
        list.Add(callback);
    }

    public void Off(ListenerEvent evt, Action<ListenerEventArgs> callback)
    {
        if (_cbs.TryGetValue(evt, out List<Action<ListenerEventArgs>>? list)) list.Remove(callback);
    }

    // ════════════════════════════════════════════════════════════════════════
    // Client attachment
    // ════════════════════════════════════════════════════════════════════════

    public void AttachClient(ComfyClient client)
    {
        if (_client is not null) DetachClient();
        _client = client;

        _hStatus          = OnStatus;
        _hServerConn      = OnServerConnected;
        _hServerRecon     = OnServerReconnected;
        _hServerDisc      = OnServerDisconnected;
        _hServerReconing  = OnServerReconnecting;
        _hExecStart       = OnExecutionStart;
        _hExecCached      = OnExecutionCached;
        _hExecuting       = OnExecuting;
        _hExecuted        = OnExecuted;
        _hProgress        = OnProgress;
        _hExecSuccess     = OnExecutionSuccess;
        _hExecError       = OnExecutionError;
        _hExecInterrupted = OnExecutionInterrupted;
        _hPreview         = OnPreview;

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

    public void DetachClient()
    {
        ComfyClient? c = _client;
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
        currentPromptId = null;
        currentNode     = null;
        progress        = 0.0;
        progressValue   = 0;
        progressMax     = 0;
        cachedNodes     = new HashSet<string>();
        executedNodes   = new HashSet<string>();
        isExecuting     = false;
        lastError       = null;
        lastImages      = new List<ImageRef>();
        previewImage    = null;
        queueRemaining  = 0;
    }

    private static string Tag(object? v) => v is null ? "none" : v.ToString() ?? "none";

    private void TraceStateTransition(string evt, object? from, object? to)
    {
        if (Equals(from, to)) return;
        _log.TraceTransition(evt, Tag(from), Tag(to));
    }

    // ════════════════════════════════════════════════════════════════════════
    // Raw -> semantic handlers
    // ════════════════════════════════════════════════════════════════════════

    private static JsonObject Payload(ComfyWsMessage message)
        => message is UnknownWsMessage unknown ? unknown.Payload : new JsonObject();

    private void OnStatus(ComfyWsMessage message)
    {
        if (message is not StatusMessage status) return;
        int remaining = status.Status.ExecInfo.QueueRemaining;
        int prev      = queueRemaining;
        queueRemaining = remaining;
        TraceStateTransition("ws.queue.remaining", prev, remaining);
        Emit(ListenerEvent.QueueUpdate, new ListenerEventArgs { remaining = remaining });
    }

    private void OnServerConnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : "disconnected";
        serverConnected    = true;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        Emit(ListenerEvent.Connected, new ListenerEventArgs { source = ComfyJson.NullableString(Payload(message), "source") });
    }

    private void OnServerReconnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : "disconnected";
        serverConnected    = true;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        Emit(ListenerEvent.Reconnected, new ListenerEventArgs { source = ComfyJson.NullableString(Payload(message), "source") });
    }

    private void OnServerDisconnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : serverConnected ? "connected" : "disconnected";
        Reset();
        serverConnected    = false;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "disconnected");
        Emit(ListenerEvent.Disconnected, new ListenerEventArgs { reason = ComfyJson.NullableString(Payload(message), "reason") });
    }

    private void OnServerReconnecting(ComfyWsMessage message)
    {
        // Reconnecting is a distinct semantic state from a deliberate/manual
        // disconnect. UI surfaces should be able to communicate "backend is
        // gone, retry loop is active" without pretending everything is simply
        // disconnected and inert.
        string prev = serverConnected ? "connected" : "disconnected";
        Reset();
        serverConnected    = false;
        serverReconnecting = true;
        TraceStateTransition("ws.connection", prev, "reconnecting");
        Emit(ListenerEvent.Reconnecting, new ListenerEventArgs { reason = ComfyJson.NullableString(Payload(message), "reason") });
    }

    private void OnExecutionStart(ComfyWsMessage message)
    {
        if (message is not ExecutionStartMessage start) return;
        string  pid        = start.PromptId;
        string? prevPrompt = currentPromptId;
        currentPromptId = pid;
        currentNode     = null;
        progress        = 0.0;
        progressValue   = 0;
        progressMax     = 0;
        cachedNodes     = new HashSet<string>();
        executedNodes   = new HashSet<string>();
        isExecuting     = true;
        lastError       = null;
        lastImages      = new List<ImageRef>();
        previewImage    = null;
        TraceStateTransition("ws.execution.prompt", prevPrompt, pid);
        TraceStateTransition("ws.execution.active", "idle", "executing");
        Emit(ListenerEvent.ExecutionStart, new ListenerEventArgs { promptId = pid });
    }

    private void OnExecutionCached(ComfyWsMessage message)
    {
        if (message is not ExecutionCachedMessage cached) return;
        string          pid   = cached.PromptId;
        List<string> nodes = cached.Nodes.ToList();
        foreach (string node in nodes) cachedNodes.Add(node);
        Emit(ListenerEvent.NodeCached, new ListenerEventArgs { promptId = pid, nodes = nodes });
    }

    private void OnExecuting(ComfyWsMessage message)
    {
        // ComfyUI protocol quirk: when data['node'] is null, the entire prompt
        // has finished executing. We don't emit ExecutionComplete here -- that
        // comes from 'execution_success'. This event only tracks which node is
        // currently live.
        if (message is not ExecutingMessage executing) return;
        string  pid  = executing.PromptId;
        string? node = executing.NodeId; // null means "prompt done"

        if (node is { Length: > 0 } nodeStr)
        {
            string? prevNode = currentNode;
            currentNode   = nodeStr;
            progress      = 0.0;
            progressValue = 0;
            progressMax   = 0;
            TraceStateTransition("ws.execution.node", prevNode, nodeStr);
            Emit(ListenerEvent.NodeStart, new ListenerEventArgs { promptId = pid, nodeId = nodeStr });
        }
        else
        {
            string? prevNode = currentNode;
            currentNode = null;
            TraceStateTransition("ws.execution.node", prevNode, "none");
        }
    }

    private void OnExecuted(ComfyWsMessage message)
    {
        if (message is not ExecutedMessage executed) return;
        string         pid    = executed.PromptId;
        string         node   = executed.NodeId;
        JsonObject? output = executed.Output;
        executedNodes.Add(node);
        progress = 1.0;

        List<ImageRef> images;
        if (output?["images"] is JsonArray imgList)
        {
            images = ImageRef.FromJson(imgList);
        }
        else
        {
            images = new List<ImageRef>();
        }
        if (images.Count > 0) lastImages = images;

        Emit(ListenerEvent.NodeComplete, new ListenerEventArgs
        {
            promptId = pid, nodeId = node, images = images
        });
    }

    private void OnProgress(ComfyWsMessage message)
    {
        if (message is not ProgressMessage progress) return;
        string pid  = progress.PromptId;
        string node = progress.NodeId;
        int val  = progress.Value;
        int mx   = progress.Max;
        double frac = mx > 0 ? (double)val / mx : 0.0;
        progressValue = val;
        progressMax   = mx;
        this.progress = frac;
        Emit(ListenerEvent.NodeProgress, new ListenerEventArgs
        {
            promptId = pid, nodeId = node, value = val, max = mx, fraction = frac
        });
    }

    private void OnExecutionSuccess(ComfyWsMessage message)
    {
        if (message is not ExecutionSuccessMessage success) return;
        string pid = success.PromptId;
        isExecuting = false;
        currentNode = null;
        progress    = 1.0;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        Emit(ListenerEvent.ExecutionComplete, new ListenerEventArgs { promptId = pid });
    }

    private void OnExecutionError(ComfyWsMessage message)
    {
        if (message is not ExecutionErrorMessage error) return;
        string pid = error.PromptId;
        RunError err = new()
        {
            PromptId         = pid,
            NodeId           = error.NodeId,
            NodeType         = error.NodeType,
            ExceptionType    = error.ExceptionType,
            ExceptionMessage = error.ExceptionMessage,
            Traceback        = error.Traceback.ToList()
        };
        isExecuting = false;
        currentNode = null;
        lastError   = err;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        _log.TraceErr("ws.execution_error", $"{err.NodeType}:{err.NodeId} {err.ExceptionMessage}");
        Emit(ListenerEvent.ExecutionError, new ListenerEventArgs { promptId = pid, error = err });
    }

    private void OnExecutionInterrupted(ComfyWsMessage message)
    {
        if (message is not ExecutionInterruptedMessage interrupted) return;
        string pid = interrupted.PromptId;
        isExecuting = false;
        currentNode = null;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        Emit(ListenerEvent.ExecutionInterrupted, new ListenerEventArgs { promptId = pid });
    }

    private void OnPreview(byte[] jpegBytes)
    {
        previewImage = jpegBytes;
        Emit(ListenerEvent.Preview, new ListenerEventArgs { data = jpegBytes });
    }

    // ════════════════════════════════════════════════════════════════════════
    // Internal -- event emission
    // ════════════════════════════════════════════════════════════════════════

    private void Emit(ListenerEvent evt, ListenerEventArgs args)
    {
        _log.TraceEvent($"ws.{evt}");
        if (!_cbs.TryGetValue(evt, out List<Action<ListenerEventArgs>>? list)) return;
        foreach (Action<ListenerEventArgs> cb in list)
        {
            try { cb(args); }
            catch (Exception) { _log.TraceErr("ws_listener.cb_failed", evt.ToString()); }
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
        int nCbs  = _cbs.Values.Sum(v => v.Count);
        string state = isExecuting ? "executing" : "idle";
        string attached = _client is not null ? $" attached={_client}" : "";
        return $"<WSListener [{state}] {nCbs} callbacks{attached}>";
    }
}
