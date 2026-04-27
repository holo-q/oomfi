using System.Text.Json.Nodes;

using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Media;
using Oomfi.Platform.Net.Ws.Messages;
using Oomfi.Platform.Net.Ws.State;

namespace Oomfi.Platform.Net.Client;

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

    public delegate void ServerConnectedHandler(string? source);
    public delegate void ServerDisconnectedHandler(string? reason);
    public delegate void QueueUpdatedHandler(int remaining);
    public delegate void ExecutionStartedHandler(PromptId promptId);
    public delegate void NodeStartedHandler(PromptId promptId, NodeId nodeId);
    public delegate void NodesCachedHandler(PromptId promptId, IReadOnlyList<NodeId> nodes);
    public delegate void NodeProgressedHandler(PromptId promptId, NodeId nodeId, int value, int max, double fraction);
    public delegate void NodeCompletedHandler(PromptId promptId, NodeId nodeId, IReadOnlyList<ImageRef> images);
    public delegate void ExecutionCompletedHandler(PromptId promptId);
    public delegate void ExecutionFailedHandler(PromptId promptId, RunError error);
    public delegate void ExecutionInterruptedHandler(PromptId promptId);
    public delegate void PreviewReceivedHandler(byte[] data);

    public event ServerConnectedHandler?      Connected;
    public event ServerConnectedHandler?      Reconnected;
    public event ServerDisconnectedHandler?   Disconnected;
    public event ServerDisconnectedHandler?   Reconnecting;
    public event QueueUpdatedHandler?         QueueUpdated;
    public event ExecutionStartedHandler?     ExecutionStarted;
    public event NodeStartedHandler?          NodeStarted;
    public event NodesCachedHandler?          NodesCached;
    public event NodeProgressedHandler?       NodeProgressed;
    public event NodeCompletedHandler?        NodeCompleted;
    public event ExecutionCompletedHandler?   ExecutionCompleted;
    public event ExecutionFailedHandler?      ExecutionFailed;
    public event ExecutionInterruptedHandler? ExecutionInterrupted;
    public event PreviewReceivedHandler?      PreviewReceived;

    // ── Execution state ────────────────────────────────────────────────
    // These are the "model" that GUI windows poll each frame.
    public PromptId?       currentPromptId;
    public NodeId?         currentNode;
    public double          progress;
    public int             progressValue;
    public int             progressMax;
    public HashSet<NodeId> cachedNodes   = new();
    public HashSet<NodeId> executedNodes = new();
    public bool            isExecuting;
    public RunError? lastError;
    public List<ImageRef>  lastImages = new();
    public byte[]?         previewImage;
    public int             queueRemaining;
    public bool            serverConnected;
    public bool            serverReconnecting;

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
        cachedNodes     = new HashSet<NodeId>();
        executedNodes   = new HashSet<NodeId>();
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
        TraceEvent(nameof(QueueUpdated));
        QueueUpdated?.Invoke(remaining);
    }

    private void OnServerConnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : "disconnected";
        serverConnected    = true;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        TraceEvent(nameof(Connected));
        Connected?.Invoke(ComfyJson.NullableString(Payload(message), "source"));
    }

    private void OnServerReconnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : "disconnected";
        serverConnected    = true;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "connected");
        TraceEvent(nameof(Reconnected));
        Reconnected?.Invoke(ComfyJson.NullableString(Payload(message), "source"));
    }

    private void OnServerDisconnected(ComfyWsMessage message)
    {
        string prev = serverReconnecting ? "reconnecting" : serverConnected ? "connected" : "disconnected";
        Reset();
        serverConnected    = false;
        serverReconnecting = false;
        TraceStateTransition("ws.connection", prev, "disconnected");
        TraceEvent(nameof(Disconnected));
        Disconnected?.Invoke(ComfyJson.NullableString(Payload(message), "reason"));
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
        TraceEvent(nameof(Reconnecting));
        Reconnecting?.Invoke(ComfyJson.NullableString(Payload(message), "reason"));
    }

    private void OnExecutionStart(ComfyWsMessage message)
    {
        if (message is not ExecutionStartMessage start) return;
        PromptId  pid        = PromptId.From(start.PromptId);
        PromptId? prevPrompt = currentPromptId;
        currentPromptId = pid;
        currentNode     = null;
        progress        = 0.0;
        progressValue   = 0;
        progressMax     = 0;
        cachedNodes     = new HashSet<NodeId>();
        executedNodes   = new HashSet<NodeId>();
        isExecuting     = true;
        lastError       = null;
        lastImages      = new List<ImageRef>();
        previewImage    = null;
        TraceStateTransition("ws.execution.prompt", prevPrompt, pid);
        TraceStateTransition("ws.execution.active", "idle", "executing");
        TraceEvent(nameof(ExecutionStarted));
        ExecutionStarted?.Invoke(pid);
    }

    private void OnExecutionCached(ComfyWsMessage message)
    {
        if (message is not ExecutionCachedMessage cached) return;
        PromptId     pid   = PromptId.From(cached.PromptId);
        List<NodeId> nodes = cached.Nodes.Select(NodeId.From).ToList();
        foreach (NodeId node in nodes) cachedNodes.Add(node);
        TraceEvent(nameof(NodesCached));
        NodesCached?.Invoke(pid, nodes);
    }

    private void OnExecuting(ComfyWsMessage message)
    {
        // ComfyUI protocol quirk: when data['node'] is null, the entire prompt
        // has finished executing. We don't emit ExecutionComplete here -- that
        // comes from 'execution_success'. This event only tracks which node is
        // currently live.
        if (message is not ExecutingMessage executing) return;
        PromptId pid  = PromptId.From(executing.PromptId);
        NodeId?  node = NodeId.FromNullable(executing.NodeId); // null means "prompt done"

        if (node is { } nodeId)
        {
            NodeId? prevNode = currentNode;
            currentNode   = nodeId;
            progress      = 0.0;
            progressValue = 0;
            progressMax   = 0;
            TraceStateTransition("ws.execution.node", prevNode, nodeId);
            TraceEvent(nameof(NodeStarted));
            NodeStarted?.Invoke(pid, nodeId);
        }
        else
        {
            NodeId? prevNode = currentNode;
            currentNode = null;
            TraceStateTransition("ws.execution.node", prevNode, "none");
        }
    }

    private void OnExecuted(ComfyWsMessage message)
    {
        if (message is not ExecutedMessage executed) return;
        PromptId    pid    = PromptId.From(executed.PromptId);
        NodeId      node   = NodeId.From(executed.NodeId);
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

        TraceEvent(nameof(NodeCompleted));
        NodeCompleted?.Invoke(pid, node, images);
    }

    private void OnProgress(ComfyWsMessage message)
    {
        if (message is not ProgressMessage progress) return;
        PromptId pid  = PromptId.From(progress.PromptId);
        NodeId   node = NodeId.From(progress.NodeId);
        int val  = progress.Value;
        int mx   = progress.Max;
        double frac = mx > 0 ? (double)val / mx : 0.0;
        progressValue = val;
        progressMax   = mx;
        this.progress = frac;
        TraceEvent(nameof(NodeProgressed));
        NodeProgressed?.Invoke(pid, node, val, mx, frac);
    }

    private void OnExecutionSuccess(ComfyWsMessage message)
    {
        if (message is not ExecutionSuccessMessage success) return;
        PromptId pid = PromptId.From(success.PromptId);
        isExecuting = false;
        currentNode = null;
        progress    = 1.0;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        TraceEvent(nameof(ExecutionCompleted));
        ExecutionCompleted?.Invoke(pid);
    }

    private void OnExecutionError(ComfyWsMessage message)
    {
        if (message is not ExecutionErrorMessage error) return;
        PromptId pid = PromptId.From(error.PromptId);
        RunError err = new()
        {
            PromptId         = pid.ToString(),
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
        TraceEvent(nameof(ExecutionFailed));
        ExecutionFailed?.Invoke(pid, err);
    }

    private void OnExecutionInterrupted(ComfyWsMessage message)
    {
        if (message is not ExecutionInterruptedMessage interrupted) return;
        PromptId pid = PromptId.From(interrupted.PromptId);
        isExecuting = false;
        currentNode = null;
        TraceStateTransition("ws.execution.active", "executing", "idle");
        TraceEvent(nameof(ExecutionInterrupted));
        ExecutionInterrupted?.Invoke(pid);
    }

    private void OnPreview(byte[] jpegBytes)
    {
        previewImage = jpegBytes;
        TraceEvent(nameof(PreviewReceived));
        PreviewReceived?.Invoke(jpegBytes);
    }

    // ════════════════════════════════════════════════════════════════════════
    // Internal -- event tracing
    // ════════════════════════════════════════════════════════════════════════

    private void TraceEvent(string evt) => _log.TraceEvent($"ws.{evt}");

    // ════════════════════════════════════════════════════════════════════════
    // Convenience -- connection lifecycle events (compat shims)
    // ════════════════════════════════════════════════════════════════════════

    public void NotifyConnected()
    {
        TraceEvent(nameof(Connected));
        Connected?.Invoke(null);
    }

    public void NotifyDisconnected()
    {
        Reset();
        TraceEvent(nameof(Disconnected));
        Disconnected?.Invoke(null);
    }

    public override string ToString()
    {
        string state = isExecuting ? "executing" : "idle";
        string attached = _client is not null ? $" attached={_client}" : "";
        return $"<WSListener [{state}]{attached}>";
    }
}
